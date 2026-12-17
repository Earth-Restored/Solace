using System.Runtime.InteropServices;

namespace Solace.ApiServer.Types.Buildplates;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct Dimension(
    int X,
    int Z
);
