namespace DlssSwapper.Linux.Gui;

public sealed class DiagnosticsWindow : OperationReportWindow
{
    public DiagnosticsWindow(string report) : this(report, null) { }
    internal DiagnosticsWindow(string report, Func<string, Task>? copyText)
        : base(LanguageAppearance.Get("DiagnosticsPage_WindowTitle", "Diagnostics"), report, false, copyText) { }
}
