namespace Solace.Host.AllInOne;

public sealed class SolaceHostStatusEventArgs(string status) : EventArgs
{
    public string Status { get; } = status;
}
