#!/usr/bin/env bash
set -euo pipefail

APK_PATH="${1:-src/Solace.Mobile.Android/bin/Debug/net11.0-android/android-x64/com.github.earth_restored.solace_server-Signed.apk}"
PKG="com.github.earth_restored.solace_server"
LOGCAT_FILE="${LOGCAT_FILE:-android-smoke-logcat.txt}"
STARTUP_TIMEOUT_SECONDS="${STARTUP_TIMEOUT_SECONDS:-180}"
SHUTDOWN_TIMEOUT_SECONDS="${SHUTDOWN_TIMEOUT_SECONDS:-45}"
HOST_PORT_OFFSET="${HOST_PORT_OFFSET:-10000}"

WEB_PORT=$((5000 + HOST_PORT_OFFSET))
LOCATOR_PORT=$((8080 + HOST_PORT_OFFSET))
AUTH_PORT=$((8088 + HOST_PORT_OFFSET))
API_PORT=$((8089 + HOST_PORT_OFFSET))
CDN_PORT=$((8090 + HOST_PORT_OFFSET))

if [ ! -f "$APK_PATH" ]; then
  echo "::error::APK not found at '$APK_PATH'"
  exit 1
fi

cleanup() {
  adb logcat -d > "$LOGCAT_FILE" 2>/dev/null || true
  for HOST_PORT in "$WEB_PORT" "$LOCATOR_PORT" "$AUTH_PORT" "$API_PORT" "$CDN_PORT"; do
    adb forward --remove "tcp:${HOST_PORT}" >/dev/null 2>&1 || true
  done
}
trap cleanup EXIT

echo "Waiting for Android device/emulator..."
if [ -z "${ANDROID_SERIAL:-}" ]; then
  EMU_SERIAL=$(adb devices | awk '/^emulator-[0-9]+[[:space:]]+device$/{print $1; exit}' || true)
  if [ -n "$EMU_SERIAL" ]; then
    export ANDROID_SERIAL="$EMU_SERIAL"
    echo "Auto-selected emulator: $ANDROID_SERIAL"
  fi
fi
adb wait-for-device
adb shell 'while [[ -z $(getprop sys.boot_completed) ]]; do sleep 2; done'

echo "Installing APK: $APK_PATH"
adb install -r -g "$APK_PATH"
adb logcat -c

echo "Forwarding server ports (offset +${HOST_PORT_OFFSET})..."
adb forward "tcp:${WEB_PORT}" tcp:5000
adb forward "tcp:${LOCATOR_PORT}" tcp:8080
adb forward "tcp:${AUTH_PORT}" tcp:8088
adb forward "tcp:${API_PORT}" tcp:8089
adb forward "tcp:${CDN_PORT}" tcp:8090

MAIN_ACTIVITY=$(adb shell cmd package resolve-activity --brief "$PKG" | tail -n 1 | tr -d '\r')
echo "Launching $MAIN_ACTIVITY and starting SolaceForegroundService via debug smoke intent..."
adb shell am start -n "$MAIN_ACTIVITY" --es solace_smoke_action start

echo "Polling Locator (:${LOCATOR_PORT}->8080) and WebPortal (:${WEB_PORT}->5000) for readiness (timeout: ${STARTUP_TIMEOUT_SECONDS}s)..."
DEADLINE=$(( $(date +%s) + STARTUP_TIMEOUT_SECONDS ))
READY=0
while [ "$(date +%s)" -lt "$DEADLINE" ]; do
  LOCATOR_CODE=$(curl -s -o /dev/null -w '%{http_code}' --max-time 3 "http://127.0.0.1:${LOCATOR_PORT}/api/v1.1/player/environment" || true)
  PORTAL_CODE=$(curl -s -o /dev/null -w '%{http_code}' --max-time 3 "http://127.0.0.1:${WEB_PORT}/api/about/info" || true)
  if [ "$LOCATOR_CODE" = "200" ] && [ "$PORTAL_CODE" = "200" ]; then
    READY=1
    break
  fi

  if adb logcat -d | grep -qE "FATAL EXCEPTION|Fatal startup error"; then
    echo "::error::Detected fatal crash during startup!"
    adb logcat -d | tail -n 120
    exit 1
  fi

  sleep 3
done

if [ "$READY" -ne 1 ]; then
  echo "::error::Timed out waiting for Solace Android server to become ready."
  adb logcat -d | tail -n 120
  exit 1
fi

echo "Verifying HTTP endpoints..."
LOCATOR_BODY=$(curl -fsS --max-time 5 "http://127.0.0.1:${LOCATOR_PORT}/api/v1.1/player/environment")
echo "$LOCATOR_BODY" | grep -q "20CA2"

curl -fsS --max-time 5 "http://127.0.0.1:${WEB_PORT}/api/about/info" >/dev/null
curl -fsS --max-time 5 "http://127.0.0.1:${WEB_PORT}/api/config/public-endpoints" >/dev/null

CDN_CODE=$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 "http://127.0.0.1:${CDN_PORT}/tile/0/0/1_1_15.png")
if [ "$CDN_CODE" != "400" ]; then
  echo "::error::Expected CDN invalid zoom to return 400, got $CDN_CODE"
  exit 1
fi

AUTH_CODE=$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 "http://127.0.0.1:${AUTH_PORT}/logout")
if [ "$AUTH_CODE" != "200" ] && [ "$AUTH_CODE" != "302" ]; then
  echo "::error::Expected AuthServer /logout to return 200 or 302, got $AUTH_CODE"
  exit 1
fi

echo "Checking logcat for crashes..."
if adb logcat -d | grep -qE "FATAL EXCEPTION|Fatal startup error"; then
  echo "::error::Fatal crash detected in logcat!"
  adb logcat -d | tail -n 120
  exit 1
fi

echo "Stopping SolaceForegroundService via debug smoke intent..."
adb shell am start -n "$MAIN_ACTIVITY" --es solace_smoke_action stop

STOP_DEADLINE=$(( $(date +%s) + SHUTDOWN_TIMEOUT_SECONDS ))
STOPPED=0
while [ "$(date +%s)" -lt "$STOP_DEADLINE" ]; do
  CODE=$(curl -s -o /dev/null -w '%{http_code}' --max-time 2 "http://127.0.0.1:${LOCATOR_PORT}/api/v1.1/player/environment" || true)
  if [ "$CODE" = "000" ] || [ -z "$CODE" ]; then
    STOPPED=1
    break
  fi
  sleep 2
done

if [ "$STOPPED" -ne 1 ]; then
  echo "::error::Server did not shut down within ${SHUTDOWN_TIMEOUT_SECONDS}s."
  exit 1
fi

echo "Android emulator smoke test PASSED!"
