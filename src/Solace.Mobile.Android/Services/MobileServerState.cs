namespace Solace.Mobile.Android.Services;

public enum MobileServerState
{
    Stopped,
    ExtractingAssets,
    StartingPostgres,
    StartingServices,
    Running,
    Stopping,
    Faulted,
}
