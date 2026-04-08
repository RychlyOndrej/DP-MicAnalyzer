namespace MicAnalyzer.Models;

public enum ExportFormat { Png, Jpeg, Svg, Excel }
public enum ExportBackground { Dark, White, Transparent }
public enum ExportReadability { Auto, Compact, Normal, Large }

public class ExportSettings
{
    public ExportFormat    Format     { get; set; } = ExportFormat.Png;
    public ExportBackground Background { get; set; } = ExportBackground.Dark;
    public ExportReadability Readability { get; set; } = ExportReadability.Auto;
    public double?         ReadabilityScaleOverride { get; set; }
    public int             Width      { get; set; } = 1920;
    public int             Height     { get; set; } = 1080;
    public int             Quality    { get; set; } = 100;   // JPEG only
    public string          FilePath   { get; set; } = string.Empty;
    public string          Metadata   { get; set; } = string.Empty;
}
