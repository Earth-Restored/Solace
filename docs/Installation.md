# Installation

## Dependencies

* [Docker](https://www.docker.com/products/docker-desktop/) *(Docker Desktop on Windows/macOS, or Docker Engine + Compose plugin on Linux)*

## Server Setup

1. Download the archive for your platform from [Releases](https://github.com/Earth-Restored/Solace/releases):
   * **Windows:** `solace-<version>-win-x64.zip` (or `win-arm64.zip`)
   * **Linux:** `solace-<version>-linux-x64.tar.gz` (or `linux-arm64.tar.gz` / `linux-arm.tar.gz`)
   * **macOS:** `solace-<version>-osx-arm64.tar.gz`
2. Extract the archive. *(Windows note: avoid extracting into a OneDrive-synced folder.)*
3. Run `solace.exe` (Windows) or `./solace` (Linux/macOS) to open the interactive menu - or run commands directly from a terminal:
   * Run **First-Time Setup** (`./solace setup`):
     * **Local / LAN (recommended for home hosting):** Pick your auto-detected local IP address, accept the Minecraft EULA (required for buildplates), and set (or auto-generate) your initial admin password.
     * **Domain:** Enter your domain, choose subdomains or ports, and choose HTTPS (Automatic Let's Encrypt via Caddy, Custom SSL certificate, or HTTP only).
   * *(Optional, for clients without a patched resource pack)* Download the vanilla resource pack from [this URL](https://cdn.mceserv.net/availableresourcepack/resourcepacks/dba38e59-091a-4826-b76a-a08d7de5a9e2-1301b0c257a311678123b9e7325d0d6c61db3c35) via Wayback Machine and replace the placeholder file inside `staticdata/resourcepacks/genoa/`.
4. Start the server via **Start Server** (`./solace start`).
5. Open the Web Portal URL shown by `solace start` (e.g. `http://localhost` or `https://your-domain`) and sign in with `admin@solace.com` and the initial admin password shown at the end of setup.
6. **Recommended:** Create a separate account for in-game sign-in. New accounts have no permissions by default; use your admin account to create roles and assign them to users.

## Common Commands

| Command | Description |
| --- | --- |
| `./solace` | Launch the interactive menu |
| `./solace setup` | Run or re-run the setup wizard |
| `./solace start` | Start containers and wait until core services are ready |
| `./solace stop` | Stop the server |
| `./solace status` | Show container status, version, endpoints, and optional asset checks |
| `./solace update` | Update Solace. Pass `--prerelease` or `--tag <tag>` for pre-releases. |
| `./solace reset-password` | Reset the `admin@solace.com` password |
| `./solace logs [service]` | Follow container logs (`--all` for full history, `--no-follow` to print and exit) |
| `./solace migrate` | Migrate data from a pre-1.0 Solace installation (see [MigratePre1.0.0.md](MigratePre1.0.0.md)) |
| `./solace service install [--user] [--auto-update] [--update-schedule <time\|OnCalendar>]` | *(Linux)* Install and enable a `systemd` service (`solace.service`) so Solace starts on boot and can be controlled via `systemctl`. Optionally pass `--auto-update` to install a `systemd` timer that periodically updates solace. |
| `./solace service uninstall` | *(Linux)* Stop, disable, and remove the `systemd` service |
| `./solace service status` | *(Linux)* Show the installed `systemd` service status |
| `./solace service print [--user]` | *(Linux)* Print the generated `systemd` unit file to stdout |

> [!TIP]
> **Custom Docker Compose overrides:** Put your own Compose customizations (such as memory/CPU limits) in `docker-compose.override.yaml` - `solace setup` writes its generated ports to `docker-compose.solace.yaml` and automatically loads `docker-compose.override.yaml` without ever overwriting it.

## Android Server App (Local Hosting)

You can host Solace directly on an Android phone (Android 10+, no Docker or Termux required) for local play on the same device:

1. Download `solace-<version>-android-arm64.apk` (or `android-x86_64.apk` for emulators) from [Releases](https://github.com/Earth-Restored/Solace/releases) and install it.
2. Open **Solace Server** and complete initial setup:
   * Set (or auto-generate) your admin password.
   * Accept the Minecraft EULA and optionally enable Buildplates.
   * Grant **Allow Background** (notifications + unrestricted battery) so Android does not suspend the server while you play.
3. Tap **Start Server**. Once running, tap **Open WebPortal** to open `http://127.0.0.1:5000` (signed in automatically as `admin@solace.com`).
4. *(Optional)* Open **⋮ --> Settings** to:
   * Import the vanilla Genoa resource pack `.zip` or Minecraft 1.20.5 client `.jar` (for 3D buildplate preview textures in WebPortal).
   * Adjust the Buildplate server RAM limit, check for in-app updates, or import a `< 1.0.0` backup (see [MigratePre1.0.0.md](MigratePre1.0.0.md)).
5. View your admin password and localhost endpoints anytime under **⋮ --> Info**.

## Client Setup

### In web-portal

1. Start the server.
2. Obtain the required game package for your device:
   * **Android:** Acquire a Minecraft Earth `.apk` file (e.g., dumped from your phone).
   * **iOS:** Acquire a Minecraft Earth `.ipa` file.
3. On the home page, click `Patch Online`.
4. Select your platform.
5. Select your `.apk` or `.ipa` file, for android, optionally the resourcepack.
6. Click **Patch**.
7. Download the patched file, transfer it to your mobile device and install it.
   * *iOS Note:* AltStore is recommended.
8. Once installed, open the patched app and play Minecraft Earth!

### In app

1. Download the [Minecraft Earth Patcher](https://github.com/Earth-Restored/Minecraft_Earth_Patcher/releases).
2. Extract the downloaded archive.
3. Obtain the required game package for your device:
   * **Android:** Acquire a Minecraft Earth `.apk` file (e.g., dumped from your phone).
   * **iOS:** Acquire a Minecraft Earth `.ipa` file.
4. Launch the patcher and select your OS platform.
5. Select your `.apk` or `.ipa` file.
6. Enter the connection details displayed on the Web Portal home page.
7. Click **Patch**.
8. Transfer the patched `.apk` or `.ipa` file to your mobile device and install it.
   * *iOS Note:* AltStore is recommended.
9. Once installed, open the patched app and play Minecraft Earth!
