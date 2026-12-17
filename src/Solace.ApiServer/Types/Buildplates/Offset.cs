using System.Runtime.InteropServices;

namespace Solace.ApiServer.Types.Buildplates;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct Offset(
    int X,
    int Y,
    int Z
);
