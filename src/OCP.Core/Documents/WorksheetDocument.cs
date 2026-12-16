namespace OCP.Core.Documents;

/// <summary>Stable identity of a region, independent of its position or content.</summary>
public readonly record struct RegionId(Guid Value)
{
    public static RegionId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out RegionId id)
    {
        var ok = Guid.TryParse(text, out var guid);
        id = new RegionId(guid);
        return ok;
    }

    public override string ToString() => Value.ToString("N");
}

public enum RegionKind
{
    /// <summary>A formula. <see cref="Region.Content"/> is the LaTeX shown by the formula editor.</summary>
    Math,

    /// <summary>Explanatory text. Never evaluated.</summary>
    Text,

    /// <summary>A picture. <see cref="Region.Image"/> holds it; <see cref="Region.Content"/> is its file name, for reference.</summary>
    Image,

    /// <summary>A grid of cells in <see cref="Region.Table"/>; a named table defines a matrix variable.</summary>
    Table,

    /// <summary>Ends the page it is on: what follows starts on the next page, on screen and in reports.</summary>
    PageBreak,

    /// <summary>A chart of expressions or data in <see cref="Region.Plot"/>, evaluated with the definitions above it.</summary>
    Plot,

    /// <summary>
    /// An equation solver in <see cref="Region.Solver"/>: solves one equation for one unknown
    /// with the definitions above it, and defines the solution for the formulas below.
    /// </summary>
    Solver,

    /// <summary>
    /// A region from another program (a Mathcad Prime program, solve block or plot) in
    /// <see cref="Region.Foreign"/>: shown read-only and written back to that program unchanged.
    /// </summary>
    Foreign,

    /// <summary>A program with loops and local names. <see cref="Region.Content"/> is its text, see ProgramText.</summary>
    Program,

    /// <summary>
    /// An Excel sheet: its workbook in <see cref="Region.Workbook"/>, shown as it stands with its
    /// inputs. <see cref="Region.Content"/> is its name. Inputs and outputs are formulas of their own.
    /// </summary>
    Excel,

    /// <summary>
    /// A section: a bar over the regions in <see cref="Region.Height"/> below it, which
    /// <see cref="Region.Collapsed"/> hides. See <see cref="Sections"/>.
    /// </summary>
    Section,

    /// <summary>
    /// A calculation block made by a plugin, such as a steel beam check: its plugin, type and
    /// parameter values in <see cref="Region.Component"/>. Kept unchanged when the plugin is missing.
    /// </summary>
    Component,

    /// <summary>
    /// A Python script: <see cref="Region.Content"/> is its code, whose "# in:" and "# out:" lines
    /// name what it reads from the worksheet and what it defines. Run only when the user lets
    /// the worksheet run scripts.
    /// </summary>
    Script,

    /// <summary>
    /// A drawing in <see cref="Region.Sketch"/> whose geometry and labels are formulas evaluated
    /// with the definitions above it; <see cref="Region.Width"/> and <see cref="Region.Height"/> are its size.
    /// </summary>
    Sketch,
}

/// <summary>A picture kept in the worksheet itself (never as a path to a file elsewhere).</summary>
/// <param name="MediaType">"image/png", "image/jpeg", "image/gif", or "image/svg+xml" (a drawing a plugin wrote; shown only as a picture, so nothing in it runs).</param>
/// <param name="Bytes">The encoded picture. Treated as immutable once created.</param>
public sealed record ImageData(string MediaType, byte[] Bytes)
{
    /// <summary>The largest picture a worksheet holds.</summary>
    public const int MaxBytes = 10 * 1024 * 1024;

    public static IReadOnlyList<string> MediaTypes { get; } = ["image/png", "image/jpeg", "image/gif", "image/svg+xml"];

    /// <summary>The media type the bytes are, judged by their signature, or null for anything else.</summary>
    public static string? Detect(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x47, 0x49, 0x46, 0x38, ..] => "image/gif",
        _ when IsSvg(bytes) => "image/svg+xml",
        _ => null,
    };

    // An SVG drawing: UTF-8 text that starts with <svg (or an XML declaration) and ends with </svg>.
    private static bool IsSvg(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 11 || bytes.Length > MaxBytes)
            return false;
        var text = System.Text.Encoding.UTF8.GetString(bytes).Trim();
        return (text.StartsWith("<svg", StringComparison.Ordinal) || text.StartsWith("<?xml", StringComparison.Ordinal) && text.Contains("<svg", StringComparison.Ordinal))
            && text.EndsWith("</svg>", StringComparison.Ordinal);
    }

    /// <summary>The file extension stored for this media type.</summary>
    public string Extension => MediaType switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/svg+xml" => ".svg",
        _ => ".gif",
    };
}

/// <summary>The workbook of an Excel region.</summary>
/// <param name="Component">Which component of the worksheet; its input and output formulas say the same.</param>
/// <param name="Workbook">The .xlsx file. Treated as immutable once created.</param>
public sealed record ExcelData(string Component, byte[] Workbook)
{
    /// <summary>The largest workbook a worksheet holds.</summary>
    public const int MaxBytes = 16 * 1024 * 1024;
}

/// <summary>A formula that is a row of an Excel component: an input to its workbook or an output from it.</summary>
/// <param name="Component">Which component of the worksheet.</param>
/// <param name="Saved">What Excel last saved for an output, as EngCal text; null if nothing.</param>
/// <param name="Imported">The formula as read: only that formula may fall back to <paramref name="Saved"/>.</param>
public sealed record ExcelRow(string Component, string? Saved, string Imported);

/// <summary>
/// A region on the worksheet.
/// </summary>
/// <param name="X">Left edge, in device-independent pixels (1/96 inch at 100 % zoom) from the left of the page content area.</param>
/// <param name="Y">Top edge, in device-independent pixels from the top of the content area of the first page; pages follow each other.</param>
public sealed record Region(RegionId Id, RegionKind Kind, double X, double Y, string Content)
{
    /// <summary>A width set by the user, e.g. the wrapping width of a text region; null fits the content.</summary>
    public double? Width { get; init; }

    /// <summary>A height set by the user; null fits the content.</summary>
    public double? Height { get; init; }

    public RegionFormat Format { get; init; } = RegionFormat.Default;

    /// <summary>It takes part in the calculation, so <see cref="RegionFormat.EvaluationOff"/> can switch it off.</summary>
    public bool CanBeDisabled => Kind is RegionKind.Math or RegionKind.Program or RegionKind.Script or RegionKind.Solver or RegionKind.Plot or RegionKind.Component || Table?.Name is not null;

    /// <summary>The picture of an image region; null for other kinds.</summary>
    public ImageData? Image { get; init; }

    /// <summary>The cells of a table region; null for other kinds.</summary>
    public TableData? Table { get; init; }

    /// <summary>The definition of a plot region; null for other kinds.</summary>
    public PlotData? Plot { get; init; }

    /// <summary>The settings of an equation solver region; null for other kinds.</summary>
    public SolverData? Solver { get; init; }

    /// <summary>The original content of a foreign region; null for other kinds.</summary>
    public ForeignData? Foreign { get; init; }

    /// <summary>The plugin, type and values of a component region; null for other kinds.</summary>
    public ComponentData? Component { get; init; }

    /// <summary>For a section a plugin wrote: which generator, and the input values it last wrote for; null otherwise.</summary>
    public GeneratorData? Generator { get; init; }

    /// <summary>For a region a plugin wrote: its section, and the input it is (null for what the plugin wrote from the inputs).</summary>
    public GeneratedTag? Generated { get; init; }

    /// <summary>Whether a section hides the regions it covers; false for other kinds.</summary>
    public bool Collapsed { get; init; }

    /// <summary>
    /// Whether a section is protected, as Mathcad's locked areas: what it covers cannot be edited,
    /// moved or deleted until it is unprotected. A guard against changing checked work by
    /// mistake, not security: anyone can unprotect it. False for other kinds.
    /// </summary>
    public bool Locked { get; init; }

    /// <summary>Where Ctrl+click on the region leads (see <see cref="Hyperlinks"/>); null for none.</summary>
    public string? Link { get; init; }

    /// <summary>The workbook of an Excel region; null for other kinds.</summary>
    public ExcelData? Workbook { get; init; }

    /// <summary>The Excel component a formula belongs to; null for any other region.</summary>
    public ExcelRow? Excel { get; init; }

    /// <summary>The input table a formula is a column of; null for any other region.</summary>
    public InputColumn? Input { get; init; }

    /// <summary>A sketch region's shapes; null for other kinds.</summary>
    public SketchData? Sketch { get; init; }

    /// <summary>The values a definition offers in a drop-down list; null for none (and for any region but a formula).</summary>
    public ChoiceList? Options { get; init; }

    /// <summary>A definition's slider or check box; null for none (and for any region but a formula).</summary>
    public InputControl? Control { get; init; }
}

/// <summary>Which way a text region's lines run: from their first strong letter (Automatic), or as set.</summary>
public enum TextDirection
{
    Auto,
    LeftToRight,
    RightToLeft,
}

public enum TextAlignment
{
    Left,
    Center,
    Right,
}

/// <summary>Named paragraph styles for text regions; formatting set on a region overrides them.</summary>
public enum TextStyle
{
    Normal,
    Heading1,
    Heading2,
}

/// <summary>How a region is drawn. The default leaves everything to the worksheet's style.</summary>
/// <param name="FontSize">In points; null uses the default size for the region kind (or its style).</param>
/// <param name="FontFamily">One of <see cref="FontFamilies"/>; null uses the worksheet's font.</param>
/// <param name="Color">"#RRGGBB"; null uses the worksheet's text colour.</param>
/// <remarks>
/// Text regions use every setting. Math regions use the font size and colour only: the
/// formula's own typesetting decides its fonts, weight and slant.
/// </remarks>
public sealed record RegionFormat(
    double? FontSize = null,
    bool Bold = false,
    bool Italic = false,
    bool Underline = false,
    string? FontFamily = null,
    string? Color = null,
    TextAlignment Alignment = TextAlignment.Left,
    TextStyle Style = TextStyle.Normal,
    bool EvaluationOff = false,
    string? Background = null,
    TextDirection Direction = TextDirection.Auto)
{
    public static RegionFormat Default { get; } = new();

    public const double MinFontSize = 4;
    public const double MaxFontSize = 96;

    /// <summary>Fonts a region may use: installed with Windows, so worksheets look the same on every machine.</summary>
    public static IReadOnlyList<string> FontFamilies { get; } =
        ["Segoe UI", "Calibri", "Cambria", "Arial", "Times New Roman", "Georgia", "Consolas", "Tahoma", "B Nazanin"];

    /// <summary>The problem with these settings, or null when they are valid.</summary>
    public string? Validate()
    {
        if (FontSize is { } size && (!double.IsFinite(size) || size < MinFontSize || size > MaxFontSize))
            return $"Font sizes must be {MinFontSize} to {MaxFontSize} pt.";
        if (FontFamily is not null && !FontFamilies.Contains(FontFamily))
            return $"Unknown font \"{FontFamily}\".";
        if (Color is not null && !IsColor(Color))
            return $"Colours are written #RRGGBB, not \"{Color}\".";
        if (Background is not null && !IsColor(Background))
            return $"Highlight colours are written #RRGGBB, not \"{Background}\".";
        if (!Enum.IsDefined(Alignment) || !Enum.IsDefined(Style) || !Enum.IsDefined(Direction))
            return "Unknown alignment, style or direction.";
        return null;
    }

    private static bool IsColor(string text) =>
        text.Length == 7 && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit);
}

/// <summary>The paper the worksheet is laid out on, in millimetres.</summary>
public sealed record PageSetup(
    double WidthMm = 210,
    double HeightMm = 297,
    double MarginTopMm = 20,
    double MarginBottomMm = 20,
    double MarginLeftMm = 20,
    double MarginRightMm = 20)
{
    public const double MinPaperMm = 50;
    public const double MaxPaperMm = 2000;

    /// <summary>The content area must keep at least this much width and height.</summary>
    public const double MinContentMm = 20;

    public static PageSetup A4 { get; } = new();

    public static PageSetup Letter { get; } = new(215.9, 279.4, 25.4, 25.4, 25.4, 25.4);

    /// <summary>ISO 216 A sizes, portrait, in millimetres: A0 is 841 × 1189.</summary>
    public static IReadOnlyList<(string Name, double WidthMm, double HeightMm)> PaperSizes { get; } =
    [
        ("A4", 210, 297), ("A3", 297, 420), ("A2", 420, 594), ("A1", 594, 841), ("A0", 841, 1189), ("Letter", 215.9, 279.4),
    ];

    public bool IsLandscape => WidthMm > HeightMm;

    /// <summary>The named paper size this page is, in either orientation, or null for a custom size.</summary>
    public string? PaperName => PaperSizes
        .FirstOrDefault(p => Same(Math.Min(WidthMm, HeightMm), p.WidthMm) && Same(Math.Max(WidthMm, HeightMm), p.HeightMm)).Name;

    /// <summary>This page on another paper size, keeping its orientation and margins.</summary>
    public PageSetup WithPaper(string name)
    {
        var (_, width, height) = PaperSizes.First(p => p.Name == name);
        return IsLandscape ? this with { WidthMm = height, HeightMm = width } : this with { WidthMm = width, HeightMm = height };
    }

    /// <summary>This page turned to portrait or landscape; the margins stay on the same sides.</summary>
    public PageSetup WithOrientation(bool landscape) =>
        landscape == IsLandscape ? this : this with { WidthMm = HeightMm, HeightMm = WidthMm };

    private static bool Same(double a, double b) => Math.Abs(a - b) < 0.5;

    public static PageSetup Default => A4;

    public double ContentWidthMm => WidthMm - MarginLeftMm - MarginRightMm;

    public double ContentHeightMm => HeightMm - MarginTopMm - MarginBottomMm;

    /// <summary>The problem with these dimensions, or null when they describe a usable page.</summary>
    public string? Validate()
    {
        double[] all = [WidthMm, HeightMm, MarginTopMm, MarginBottomMm, MarginLeftMm, MarginRightMm];
        if (all.Any(v => !double.IsFinite(v)))
            return "Page dimensions must be numbers.";
        if (WidthMm is < MinPaperMm or > MaxPaperMm || HeightMm is < MinPaperMm or > MaxPaperMm)
            return $"The paper must be {MinPaperMm} to {MaxPaperMm} mm wide and high.";
        if (all.Skip(2).Any(m => m < 0))
            return "Margins cannot be negative.";
        if (ContentWidthMm < MinContentMm || ContentHeightMm < MinContentMm)
            return $"The margins leave less than {MinContentMm} mm of page for content.";
        return null;
    }
}

/// <summary>How results are written: EngCal's own, or one of Mathcad's result formats.</summary>
public enum ResultStyle
{
    /// <summary>A number of digits in all, before and after the point: 4 shows 30.444433 as 30.44.</summary>
    Significant,

    /// <summary>Mathcad's General: decimals, and ×10ⁿ from the exponential threshold on.</summary>
    General,

    /// <summary>Mathcad's Decimal: decimals, never ×10ⁿ.</summary>
    Decimal,

    /// <summary>Mathcad's Scientific: always ×10ⁿ, with one digit before the point.</summary>
    Scientific,

    /// <summary>Mathcad's Engineering: ×10ⁿ with n a multiple of 3, as kilo and mega.</summary>
    Engineering,
}

/// <summary>Per-worksheet display options, saved with the document.</summary>
/// <param name="UnitPreset">The unit system results are shown in: "SI", "USCS" or "CGS" (see <see cref="Units.UnitPreferences.Presets"/>), with <see cref="UnitChoices"/> over it.</param>
/// <param name="SignificantDigits">The digits results show in all, for <see cref="ResultStyle.Significant"/>.</param>
/// <param name="DecimalPlaces">The decimals results show in Mathcad's formats (its precision); null for <see cref="ResultStyle.Significant"/>.</param>
/// <param name="ArrayOrigin">The index of the first element of a vector or matrix: 0 (EngCal's default) or 1, as Mathcad's ORIGIN.</param>
public sealed record DocumentSettings(string UnitPreset = "SI", int SignificantDigits = 4, int? DecimalPlaces = null, int ArrayOrigin = 0)
{
    /// <summary>
    /// The units chosen for some quantities over those of the unit system, e.g. mm for lengths.
    /// A new worksheet shows mm, kN, kN/m, kN·m and MPa (<see cref="Units.UnitChoices.Structural"/>).
    /// </summary>
    public Units.UnitChoices UnitChoices { get; init; } = Units.UnitChoices.Structural;

    public const int MaxDecimalPlaces = 15;
    public const int MaxExponentialThreshold = 15;
    public const int MaxZeroThreshold = 307;
    public const int DefaultPrecision = 3;
    public const int DefaultExponentialThreshold = 3;
    public const int DefaultZeroThreshold = 15;

    public static DocumentSettings Default { get; } = new();

    /// <summary>Which of Mathcad's formats <see cref="DecimalPlaces"/> is for: Decimal unless another was chosen.</summary>
    public ResultStyle DecimalStyle { get; init; } = ResultStyle.Decimal;

    /// <summary>Keep the zeros after the last digit, to the precision: 0.5000 rather than 0.5.</summary>
    public bool TrailingZeros { get; init; }

    /// <summary>
    /// Show each result with the values put into its formula, for checking:
    /// σ := M/W = 45 kN·m / 300 cm³ = 150 MPa.
    /// </summary>
    public bool ShowValues { get; init; }

    /// <summary>Mathcad's General shows ×10ⁿ for numbers of 10^this or more, or under 10^-this.</summary>
    public int ExponentialThreshold { get; init; } = DefaultExponentialThreshold;

    /// <summary>A result smaller than 10^-this shows as 0, as Mathcad does (rounding noise such as 1×10⁻¹⁷).</summary>
    public int ZeroThreshold { get; init; } = DefaultZeroThreshold;

    /// <summary>The format results are written in.</summary>
    public ResultStyle Style => DecimalPlaces is null ? ResultStyle.Significant : DecimalStyle;

    /// <summary>These settings in another format, keeping its precision or Mathcad's default of 3.</summary>
    public DocumentSettings WithStyle(ResultStyle style) => style == ResultStyle.Significant
        ? this with { DecimalPlaces = null }
        : this with { DecimalPlaces = DecimalPlaces ?? DefaultPrecision, DecimalStyle = style };
}

/// <summary>The title block printed at the top of a calculation report. All fields are free text.</summary>
/// <param name="Reference">The calculation or document number.</param>
/// <param name="Date">As it should be printed; empty means the date of export.</param>
public sealed record TitleBlock(
    string Project = "",
    string Title = "",
    string Reference = "",
    string Engineer = "",
    string Checker = "",
    string Revision = "",
    string Date = "")
{
    public static TitleBlock Empty { get; } = new();

    public const int MaxFieldLength = 200;
}

/// <summary>
/// A worksheet: regions placed on a page. Math regions are evaluated in reading order,
/// top to bottom and then left to right, so moving a region can change what it sees.
/// </summary>
public sealed class WorksheetDocument
{
    private readonly List<Region> _regions = [];

    public WorksheetDocument()
    {
    }

    public WorksheetDocument(IEnumerable<Region> regions, DocumentSettings? settings = null)
    {
        Replace(regions);
        Settings = settings ?? DocumentSettings.Default;
    }

    public DocumentSettings Settings { get; set; } = DocumentSettings.Default;

    public TitleBlock TitleBlock { get; set; } = TitleBlock.Empty;

    public PageSetup PageSetup { get; set; } = PageSetup.Default;

    public IReadOnlyList<Region> Regions => _regions;

    /// <summary>Replaces all regions, e.g. with the editor's current state.</summary>
    public void Replace(IEnumerable<Region> regions)
    {
        var list = regions.ToList();
        var duplicate = list.GroupBy(r => r.Id).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"Region {duplicate.Key} appears more than once.", nameof(regions));

        _regions.Clear();
        _regions.AddRange(list);
    }

    /// <summary>
    /// Copies what an editor that only knows region positions and content leaves out:
    /// settings, title block, page setup, and each region's size and format (matched by id).
    /// Regions that are new in this document keep their own values.
    /// </summary>
    public void CarryOverFrom(WorksheetDocument previous)
    {
        Settings = previous.Settings;
        TitleBlock = previous.TitleBlock;
        PageSetup = previous.PageSetup;

        var earlier = previous._regions.ToDictionary(r => r.Id);
        for (var i = 0; i < _regions.Count; i++)
        {
            if (earlier.TryGetValue(_regions[i].Id, out var old))
                _regions[i] = _regions[i] with { Width = old.Width, Height = old.Height, Format = old.Format, Input = old.Input };
        }
    }

    /// <summary>All regions in reading order: by Y, then by X, then by id for a stable order.</summary>
    public IReadOnlyList<Region> InEvaluationOrder() =>
        _regions.OrderBy(r => r.Y).ThenBy(r => r.X).ThenBy(r => r.Id.Value).ToList();
}
