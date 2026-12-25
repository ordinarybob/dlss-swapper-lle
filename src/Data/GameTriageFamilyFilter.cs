using System;

namespace DLSS_Swapper.Data;

[Flags]
public enum GameTriageFamilyFilter
{
    None = 0,
    Dlss = 1 << 0,
    DlssFg = 1 << 1,
    DlssRr = 1 << 2,
    Fsr31 = 1 << 3,
    XeSs = 1 << 4,
    Streamline = 1 << 5,
}
