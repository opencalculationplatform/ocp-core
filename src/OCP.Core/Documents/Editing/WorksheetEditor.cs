using OCP.Core.Persistence;

namespace OCP.Core.Documents.Editing;

/// <summary>How a selection request combines with the current selection.</summary>
public enum SelectionMode
{
    /// <summary>The given regions become the selection.</summary>
    Replace,

    /// <summary>The given regions are added to the selection.</summary>
    Add,

    /// <summary>Each given region is added if unselected and removed if selected.</summary>
    Toggle,
}

/// <summary>
/// All changes to a worksheet's regions go through here: insert, delete, move, resize,
/// content and format, and the page setup. Each change is one undo step, and the editor
/// owns the selection.
/// </summary>
/// <remarks>
/// <para>
/// Requests may come from the worksheet page and can be out of date (for example a move
/// of a region that an undo has just removed). They are therefore not errors: ids that
/// no longer exist are ignored, and a request that changes nothing is not recorded.
/// Every method that edits returns whether the document changed.
/// </para>
/// <para>
/// Content typed into one region is merged into a single undo step until
/// <see cref="EndContentEditing"/> is called (when the user leaves the region), so undo
/// takes back a whole editing session rather than one keystroke.
/// </para>
/// </remarks>
public sealed class WorksheetEditor
{
    /// <summary>Undo steps kept; older ones are dropped.</summary>
    public const int MaxUndoSteps = 200;

    private readonly LinkedList<Step> _undo = new();
    private readonly Stack<Step> _redo = new();
    private HashSet<RegionId> _selection = [];

    // The region whose content edits are being merged into the last undo step, if any.
    private RegionId? _contentSession;

    public WorksheetEditor(WorksheetDocument document) => Document = document;

    public WorksheetDocument Document { get; }

    /// <summary>Increases with every change to the regions, including undo and redo.</summary>
    public long Revision { get; private set; }

    public IReadOnlySet<RegionId> Selection => _selection;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>What undo would take back, e.g. "Move", or null.</summary>
    public string? UndoDescription => _undo.Last?.Value.Description;

    public string? RedoDescription => _redo.TryPeek(out var step) ? step.Description : null;

    /// <summary>Raised after every change to the regions or the selection.</summary>
    public event EventHandler? Changed;

    // --- Selection (not undoable by itself; undo restores the selection of its step) ---

    public void Select(IEnumerable<RegionId> ids, SelectionMode mode = SelectionMode.Replace)
    {
        var existing = ids.Where(Exists);
        var next = mode == SelectionMode.Replace ? new HashSet<RegionId>() : new HashSet<RegionId>(_selection);
        foreach (var id in existing)
        {
            if (mode == SelectionMode.Toggle && !next.Add(id))
                next.Remove(id);
            else
                next.Add(id);
        }
        SetSelection(next);
    }

    public void SelectAll() => SetSelection(Document.Regions.Select(r => r.Id).ToHashSet());

    public void ClearSelection() => SetSelection([]);

    // --- Edits ---

    /// <summary>Adds a region and selects it.</summary>
    /// <returns>The new region's id.</returns>
    public RegionId Insert(RegionKind kind, double x, double y, string content = "")
    {
        var id = RegionId.New();
        Insert(id, kind, x, y, content);
        return id;
    }

    /// <summary>Adds a region with an id chosen by the caller (e.g. the page that created it) and selects it.</summary>
    /// <returns>False when a region with this id already exists.</returns>
    public bool Insert(RegionId id, RegionKind kind, double x, double y, string content, RegionFormat? format = null, TableData? table = null, PlotData? plot = null, SolverData? solver = null, SketchData? sketch = null)
    {
        CheckContent(content);
        CheckFormat(format ?? RegionFormat.Default);
        if (kind is RegionKind.Image or RegionKind.PageBreak or RegionKind.Foreign or RegionKind.Excel or RegionKind.Section)
            throw new ArgumentException($"{kind} regions are inserted with their own method.", nameof(kind));
        if ((kind == RegionKind.Table) != (table is not null))
            throw new ArgumentException("A table region, and only a table region, has table data.", nameof(table));
        CheckTable(table);
        if ((kind == RegionKind.Plot) != (plot is not null))
            throw new ArgumentException("A plot region, and only a plot region, has a plot definition.", nameof(plot));
        CheckPlot(plot);
        if ((kind == RegionKind.Solver) != (solver is not null))
            throw new ArgumentException("A solver region, and only a solver region, has solver settings.", nameof(solver));
        CheckSolver(solver);
        if ((kind == RegionKind.Sketch) != (sketch is not null))
            throw new ArgumentException("A sketch region, and only a sketch region, has a sketch.", nameof(sketch));
        CheckSketch(sketch);
        if (Exists(id))
            return false;
        var region = new Region(id, kind, Clamp(x), Clamp(y), content)
        {
            Format = format ?? RegionFormat.Default, Table = table, Plot = plot, Solver = solver, Sketch = sketch,
            Width = kind == RegionKind.Sketch ? SketchWidth : null, Height = kind == RegionKind.Sketch ? SketchHeight : null,
        };
        var description = kind switch { RegionKind.Table => "Insert table", RegionKind.Plot => "Insert plot", RegionKind.Solver => "Insert equation solver", RegionKind.Sketch => "Insert sketch", _ => "Insert" };
        return Apply(description, Document.Regions.Append(region).ToList(), [region.Id]);
    }

    /// <summary>Replaces a table's cells, name or header setting; one undo step per change.</summary>
    public bool SetTable(RegionId id, TableData table)
    {
        CheckTable(table);
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Kind != RegionKind.Table)
            return false;
        return Update(id, "Edit table", r => r with { Table = table });
    }

    /// <summary>Replaces a solver's settings; one undo step per change.</summary>
    public bool SetSolver(RegionId id, SolverData solver)
    {
        CheckSolver(solver);
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Kind != RegionKind.Solver)
            return false;
        return Update(id, "Edit equation solver", r => r with { Solver = solver });
    }

    /// <summary>
    /// Changes a component's parameter values, name or whether its calculation shows; one undo
    /// step per change. Its plugin, type and the fields this version does not know are kept.
    /// </summary>
    public bool SetComponent(RegionId id, IReadOnlyDictionary<string, string> values, string? name, bool expanded)
    {
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Component is not { } current)
            return false;
        var changed = current with { Values = new Dictionary<string, string>(values, StringComparer.Ordinal), Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(), Expanded = expanded };
        if (changed.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(values));
        if (changed.Name == current.Name && changed.Expanded == current.Expanded && changed.Values.Count == current.Values.Count
            && changed.Values.All(pair => current.Values.TryGetValue(pair.Key, out var old) && old == pair.Value))
            return false;
        return Update(id, "Edit component", r => r with { Component = changed });
    }

    /// <summary>
    /// Adds regions made by the host with their own ids (a section a plugin wrote, with its
    /// inputs), moving what stands at or below <paramref name="at"/> down by <paramref name="room"/>,
    /// as one undo step.
    /// </summary>
    public void InsertGenerated(IReadOnlyList<Region> regions, double at, double room, string description)
    {
        foreach (var region in regions)
        {
            CheckContent(region.Content);
            if (Exists(region.Id))
                throw new ArgumentException("A region with this id already exists.", nameof(regions));
            if (region.Generator?.Validate() is { } problem)
                throw new ArgumentException(problem, nameof(regions));
        }
        var moved = Document.Regions.Select(r => r.Y >= at ? r with { Y = Clamp(r.Y + room) } : r);
        Apply(description, moved.Concat(regions).ToList(), regions.Where(r => r.Generator is not null).Select(r => r.Id));
    }

    /// <summary>
    /// Writes a generated section again: removes what the plugin wrote before (its inputs, and
    /// regions the user added, stay), adds <paramref name="outputs"/>, sets the section's height,
    /// title and signature, and moves what stands below the section by the change in height.
    /// It is not an undo step of its own but part of the edit that made it necessary (see
    /// <see cref="Follow"/>), so undo brings back the inputs and what was written from them together.
    /// </summary>
    /// <returns>False when the section is gone.</returns>
    public bool ReplaceGenerated(RegionId section, string title, string signature, string? pluginVersion, double height, IReadOnlyList<Region> outputs,
        IReadOnlyDictionary<RegionId, ChoiceList?>? inputOptions = null)
    {
        var index = IndexOf(section);
        if (index < 0 || Document.Regions[index] is not { Generator: { } generator } owner)
            return false;
        CheckSize(height, nameof(height));
        var oldBottom = owner.Y + (owner.Height ?? 0);
        var shift = owner.Y + height - oldBottom;
        var kept = Document.Regions
            .Where(r => r.Generated is not { } tag || tag.Section != section || tag.IsInput)
            .Select(r => r.Id == section
                ? r with { Height = height, Content = title, Generator = generator with { Signature = signature, PluginVersion = pluginVersion ?? generator.PluginVersion } }
                : inputOptions is not null && inputOptions.TryGetValue(r.Id, out var options) && r.Generated?.Section == section ? r with { Options = options }   // the plugin's choices for an input
                : r.Y >= oldBottom && r.Generated?.Section != section ? r with { Y = Clamp(r.Y + shift) } : r);
        return Follow(kept.Concat(outputs).ToList());
    }

    /// <summary>
    /// Gives a formula a drop-down list of values, or takes it away (null), as one undo step.
    /// The formula keeps its content; picking a value is an ordinary edit of it.
    /// </summary>
    public bool SetOptions(RegionId id, ChoiceList? options)
    {
        if (options?.Validate() is { } problem)
            throw new ArgumentException($"The drop-down list is invalid: {problem}.", nameof(options));
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Kind != RegionKind.Math || Equals(Document.Regions[index].Options, options))
            return false;
        return Update(id, options is null ? "Remove drop-down list" : "Drop-down list", r => r with { Options = options, Control = options is null ? r.Control : null });
    }

    /// <summary>
    /// Gives a definition a slider or check box, or takes it away (null), as one undo step; a
    /// drop-down list it had goes, and <paramref name="content"/> (when given) becomes its
    /// formula, e.g. a value the control can show.
    /// </summary>
    public bool SetControl(RegionId id, InputControl? control, string? content = null)
    {
        if (control?.Validate() is { } problem)
            throw new ArgumentException($"The control is invalid: {problem}.", nameof(control));
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Kind != RegionKind.Math)
            return false;
        var region = Document.Regions[index];
        if (Equals(region.Control, control) && (content is null || content == region.Content))
            return false;
        var description = control is null ? "Remove control" : control.Kind == ControlKind.Slider ? "Slider" : "Check box";
        return Update(id, description, r => r with { Control = control, Options = control is null ? r.Options : null, Content = content ?? r.Content });
    }

    /// <summary>The size a new sketch is drawn at, in DIP.</summary>
    public const double SketchWidth = 480, SketchHeight = 220;

    /// <summary>Replaces a sketch's shapes or unit; one undo step per change.</summary>
    public bool SetSketch(RegionId id, SketchData sketch)
    {
        CheckSketch(sketch);
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Kind != RegionKind.Sketch)
            return false;
        return Update(id, "Edit sketch", r => r with { Sketch = sketch });
    }

    /// <summary>Replaces a plot's definition; one undo step per change.</summary>
    public bool SetPlot(RegionId id, PlotData plot)
    {
        CheckPlot(plot);
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Kind != RegionKind.Plot)
            return false;
        return Update(id, "Edit plot", r => r with { Plot = plot });
    }

    /// <summary>
    /// Ends the page at <paramref name="y"/>: the break goes there and every region at or below
    /// it moves down to the start of the next page, as one undo step.
    /// </summary>
    public RegionId InsertPageBreak(double y)
    {
        var page = PageGeometry.From(Document.PageSetup);
        y = Clamp(y);
        var shift = (page.PageOf(y) + 1) * page.ContentHeight - y;
        var moved = Document.Regions.Select(r => r.Y >= y ? r with { Y = Clamp(r.Y + shift) } : r);
        var pageBreak = new Region(RegionId.New(), RegionKind.PageBreak, 0, y, string.Empty);
        Apply("Insert page break", moved.Append(pageBreak).ToList(), [pageBreak.Id]);
        return pageBreak.Id;
    }

    /// <summary>Adds a picture, shown at <paramref name="width"/> × <paramref name="height"/>, and selects it.</summary>
    /// <param name="name">The picture's file name, kept for reference.</param>
    public RegionId InsertImage(double x, double y, ImageData image, double width, double height, string name)
    {
        if (image.Bytes.Length > ImageData.MaxBytes || ImageData.Detect(image.Bytes) != image.MediaType)
            throw new ArgumentException("The picture is not a PNG, JPEG or GIF of at most 10 MB.", nameof(image));
        CheckSize(width, nameof(width));
        CheckSize(height, nameof(height));
        CheckContent(name);
        var region = new Region(RegionId.New(), RegionKind.Image, Clamp(x), Clamp(y), name)
        {
            Image = image,
            Width = width,
            Height = height,
        };
        Apply("Insert picture", Document.Regions.Append(region).ToList(), [region.Id]);
        return region.Id;
    }

    /// <summary>Adds an Excel sheet, shown at <paramref name="width"/> × <paramref name="height"/>, and selects it.</summary>
    /// <param name="name">The workbook's name, kept for reference.</param>
    public RegionId InsertExcel(double x, double y, ExcelData workbook, double width, double height, string name)
    {
        if (workbook.Workbook.Length > ExcelData.MaxBytes)
            throw new ArgumentException($"The workbook is larger than {ExcelData.MaxBytes / (1024 * 1024)} MB.", nameof(workbook));
        CheckSize(width, nameof(width));
        CheckSize(height, nameof(height));
        CheckContent(name);
        var region = new Region(RegionId.New(), RegionKind.Excel, Clamp(x), Clamp(y), name)
        {
            Workbook = workbook,
            Width = width,
            Height = height,
        };
        Apply("Insert Excel sheet", Document.Regions.Append(region).ToList(), [region.Id]);
        return region.Id;
    }

    /// <summary>Replaces an Excel sheet's workbook, as one undo step.</summary>
    public bool SetWorkbook(RegionId id, byte[] workbook)
    {
        if (workbook.Length > ExcelData.MaxBytes)
            throw new ArgumentException($"The workbook is larger than {ExcelData.MaxBytes / (1024 * 1024)} MB.", nameof(workbook));
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Workbook is null)
            return false;
        return Update(id, "Edit Excel workbook", r => r with { Workbook = r.Workbook! with { Workbook = workbook } });
    }

    /// <summary>
    /// Adds an input or output formula of an Excel component at <paramref name="y"/>, moving
    /// what is at or below that down by <paramref name="room"/>, and selects it.
    /// </summary>
    public RegionId InsertExcelRow(string component, double x, double y, string content, double room)
    {
        CheckContent(content);
        y = Clamp(y);
        var moved = Document.Regions.Select(r => r.Y >= y ? r with { Y = Clamp(r.Y + room) } : r);
        var row = new Region(RegionId.New(), RegionKind.Math, Clamp(x), y, content) { Excel = new ExcelRow(component, null, content) };
        Apply("Add Excel input or output", moved.Append(row).ToList(), [row.Id]);
        return row.Id;
    }

    /// <summary>
    /// Adds a section at <paramref name="y"/>, moving what is at or below it down by
    /// <paramref name="room"/> for its bar, and selects it. What it holds is what stands in its
    /// <paramref name="height"/>.
    /// </summary>
    /// <returns>False when a region with this id already exists.</returns>
    public bool InsertSection(RegionId id, double y, double height, double room)
    {
        CheckSize(height, nameof(height));
        if (Exists(id))
            return false;
        y = Clamp(y);
        var moved = Document.Regions.Select(r => r.Y >= y ? r with { Y = Clamp(r.Y + room) } : r);
        var section = new Region(id, RegionKind.Section, 0, y, string.Empty) { Height = height };
        return Apply("Insert section", moved.Append(section).ToList(), [id]);
    }

    /// <summary>
    /// Removes blank space below <paramref name="y"/>, as one undo step: every region that
    /// starts below it moves up by <paramref name="height"/>, but never above <paramref name="y"/>,
    /// and a section reaching across it gets shorter by the part of that space it held.
    /// </summary>
    /// <returns>False when nothing is below.</returns>
    public bool RemoveSpace(double y, double height)
    {
        CheckSize(height, nameof(height));
        y = Clamp(y);
        var below = Document.Regions.Where(r => r.Y > y).ToList();
        if (below.Count == 0)
            return false;
        var amount = Math.Min(height, below.Min(r => r.Y) - y);
        if (amount <= 0)
            return false;
        var regions = Document.Regions.Select(r =>
            r.Y > y ? r with { Y = r.Y - amount }
            : r.Kind == RegionKind.Section && r.Height is { } h && r.Y + h > y ? r with { Height = Math.Max(Sections.BarHeight, h - Math.Min(amount, r.Y + h - y)) }
            : r).ToList();
        return Apply("Delete blank space", regions, _selection);
    }

    /// <summary>
    /// Adds blank space below <paramref name="y"/>, as one undo step: every region that starts
    /// below it moves down by <paramref name="height"/>, and a section reaching across it gets
    /// longer by as much.
    /// </summary>
    /// <returns>False when nothing is below.</returns>
    public bool InsertSpace(double y, double height)
    {
        CheckSize(height, nameof(height));
        y = Clamp(y);
        if (height <= 0 || Document.Regions.All(r => r.Y <= y))
            return false;
        var regions = Document.Regions.Select(r =>
            r.Y > y ? r with { Y = Clamp(r.Y + height) }
            : r.Kind == RegionKind.Section && r.Height is { } h && r.Y + h > y ? r with { Height = h + height }
            : r).ToList();
        return Apply("Insert blank space", regions, _selection);
    }

    /// <summary>Collapses or expands a section, as one undo step.</summary>
    /// <summary>Gives regions a hyperlink, or takes it away (null), as one undo step.</summary>
    public bool SetLink(IEnumerable<RegionId> ids, string? link)
    {
        if (link is { Length: > Hyperlinks.MaxLength })
            throw new ArgumentException("A link is at most 2048 characters.", nameof(link));
        var targets = ids.ToHashSet();
        var value = string.IsNullOrWhiteSpace(link) ? null : link.Trim();
        var regions = Document.Regions.Select(r => targets.Contains(r.Id) ? r with { Link = value } : r).ToList();
        return Apply(value is null ? "Remove hyperlink" : "Hyperlink", regions, _selection);
    }

    /// <summary>Protects or unprotects sections, as one undo step.</summary>
    public bool SetLocked(IEnumerable<RegionId> sections, bool locked)
    {
        var targets = sections.ToHashSet();
        var regions = Document.Regions.Select(r => r.Kind == RegionKind.Section && targets.Contains(r.Id) ? r with { Locked = locked } : r).ToList();
        return Apply(locked ? "Protect section" : "Unprotect section", regions, _selection);
    }

    public bool SetCollapsed(RegionId id, bool collapsed)
    {
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Kind != RegionKind.Section || Document.Regions[index].Collapsed == collapsed)
            return false;
        return Update(id, collapsed ? "Collapse section" : "Expand section", r => r with { Collapsed = collapsed });
    }

    /// <summary>
    /// Removes regions; by default the selection. A plugin's section goes with everything the
    /// plugin wrote for it, its inputs included.
    /// </summary>
    public bool Delete(IEnumerable<RegionId>? ids = null)
    {
        var doomed = (ids ?? _selection).ToHashSet();
        doomed.UnionWith(Document.Regions.Where(r => r.Generated is { } tag && doomed.Contains(tag.Section)).Select(r => r.Id));
        var remaining = Document.Regions.Where(r => !doomed.Contains(r.Id)).ToList();
        if (remaining.Count == Document.Regions.Count)
            return false;
        return Apply(doomed.Count == 1 ? "Delete region" : "Delete regions", remaining, []);
    }

    /// <summary>
    /// Adds copies of regions with their top left corner at (<paramref name="x"/>, <paramref name="y"/>),
    /// as one undo step, and selects them.
    /// </summary>
    /// <remarks>
    /// The copies are new regions: an input table or Excel sheet copied gets a name of its own,
    /// and formulas copied with that sheet follow it. A formula copied without its sheet still
    /// belongs to the original.
    /// </remarks>
    /// <returns>The new regions' ids; empty when there was nothing to paste.</returns>
    public IReadOnlyList<RegionId> Paste(IReadOnlyList<Region> regions, double x, double y) => Paste(regions, x, y, null);

    /// <summary>
    /// Adds copies of <paramref name="regions"/> as <see cref="Paste(IReadOnlyList{Region}, double, double)"/> does, named
    /// <paramref name="description"/> in the undo history (e.g. "Insert template").
    /// </summary>
    public IReadOnlyList<RegionId> Paste(IReadOnlyList<Region> regions, double x, double y, string? description)
    {
        foreach (var region in regions)
            if (region.Component?.Validate() is { } problem)
                throw new ArgumentException(problem, nameof(regions));
        if (regions.Count == 0)
            return [];
        var (left, top) = (regions.Min(r => r.X), regions.Min(r => r.Y));
        var tables = regions.Where(r => r.Input is not null).Select(r => r.Input!.Table).Distinct().ToDictionary(t => t, _ => $"table{Guid.NewGuid():N}");
        var components = regions.Where(r => r.Workbook is not null).Select(r => r.Workbook!.Component).Distinct().ToDictionary(c => c, _ => $"book{Guid.NewGuid():N}");
        // A generated section copied with its regions stays theirs; a region copied without its
        // section becomes ordinary content.
        var ids = regions.ToDictionary(r => r.Id, _ => RegionId.New());
        var copies = regions.Select(r => r with
        {
            Id = ids[r.Id],
            Generated = r.Generated is { } tag && ids.TryGetValue(tag.Section, out var section) ? tag with { Section = section } : null,
            X = Clamp(x + r.X - left),
            Y = Clamp(y + r.Y - top),
            Input = r.Input is { } input ? input with { Table = tables[input.Table] } : null,
            Workbook = r.Workbook is { } book ? book with { Component = components[book.Component] } : null,
            Excel = r.Excel is { } row && components.TryGetValue(row.Component, out var component) ? row with { Component = component } : r.Excel,
        }).ToList();
        Apply(description ?? (copies.Count == 1 ? "Paste region" : "Paste regions"), Document.Regions.Concat(copies).ToList(), copies.Select(r => r.Id));
        return copies.Select(r => r.Id).ToList();
    }

    /// <summary>Moves regions by an offset; by default the selection. Positions stop at 0.</summary>
    public bool Move(double dx, double dy, IEnumerable<RegionId>? ids = null)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
            throw new ArgumentException("A move needs finite offsets.");
        var moving = (ids ?? _selection).ToHashSet();
        return Apply("Move", Document.Regions
            .Select(r => moving.Contains(r.Id) ? r with { X = Clamp(r.X + dx), Y = Clamp(r.Y + dy) } : r)
            .ToList(), _selection);
    }

    /// <summary>Sets or clears (null) a region's width and height.</summary>
    public bool Resize(RegionId id, double? width, double? height)
    {
        CheckSize(width, nameof(width));
        CheckSize(height, nameof(height));
        return Update(id, "Resize", r => r with { Width = width, Height = height });
    }

    /// <summary>
    /// Resizes an Excel sheet or a picture as one undo step. When it grows, what stands below it
    /// moves down with it. When it shrinks nothing moves: regions beside it can run on lower
    /// down, and moved up they would land among others and change the order of calculation.
    /// </summary>
    public bool ResizeShown(RegionId id, double width, double height)
    {
        CheckSize(width, nameof(width));
        CheckSize(height, nameof(height));
        var index = IndexOf(id);
        if (index >= 0 && Document.Regions[index].Kind == RegionKind.Section)
            return Update(id, "Resize section", r => r with { Height = height });
        if (index < 0 || Document.Regions[index] is not { Kind: RegionKind.Excel or RegionKind.Image or RegionKind.Sketch or RegionKind.Plot } shown)
            return false;
        // A plot at its default size has none: the page draws it 270 high (a diagram 200).
        if ((shown.Height ?? (shown.Plot is { } plot ? (plot.Style == PlotStyle.Diagram ? 200 : 270) : null)) is not { } before)
            return false;
        var bottom = shown.Y + before;
        return Apply("Resize", Document.Regions
            .Select(r => r.Id == id ? r with { Width = width, Height = height } : r.Y >= bottom && height > before ? r with { Y = Clamp(r.Y + height - before) } : r)
            .ToList(), _selection);
    }

    /// <summary>
    /// Makes an input table what the columns say, as one undo step: formulas it has are rewritten,
    /// new ones added where it stands, and those no longer among the columns removed.
    /// </summary>
    public bool SetInputTable(string table, double x, double y, IReadOnlyList<InputColumnEdit> columns)
    {
        var formulas = columns.Select(c => InputTable.Formula(c.Column)).ToList();
        foreach (var formula in formulas)
            CheckContent(formula);
        var kept = columns.Select((c, i) => (c.Id, i)).ToDictionary(c => c.Id, c => c.i);
        var regions = new List<Region>();
        foreach (var region in Document.Regions)
        {
            if (region.Input?.Table != table)
                regions.Add(region);
            else if (kept.Remove(region.Id, out var index))
                regions.Add(region with { Content = formulas[index], Input = new InputColumn(table, index) });
        }
        foreach (var (id, index) in kept.OrderBy(c => c.Value))
            regions.Add(new Region(id, RegionKind.Math, Clamp(x), Clamp(y), formulas[index]) { Input = new InputColumn(table, index) });
        return Apply("Edit input table", regions, _selection);
    }

    /// <summary>Sets the width a formula wraps at, or clears it (null) for one line. Nothing else on the page moves.</summary>
    public bool SetFormulaWidth(RegionId id, double? width)
    {
        CheckSize(width, nameof(width));
        var index = IndexOf(id);
        // A formula wraps its pieces at this width; a text wraps its lines.
        return index >= 0 && Document.Regions[index].Kind is RegionKind.Math or RegionKind.Text
            && Update(id, Document.Regions[index].Kind == RegionKind.Text ? "Resize text" : "Resize formula", r => r with { Width = width });
    }

    public bool SetFormat(RegionFormat format, IEnumerable<RegionId>? ids = null) => UpdateFormat(_ => format, ids);

    /// <summary>
    /// Changes the format of each region (by default the selection) as one undo step, e.g.
    /// making them bold while each keeps its own size.
    /// </summary>
    public bool UpdateFormat(Func<RegionFormat, RegionFormat> change, IEnumerable<RegionId>? ids = null)
    {
        var targets = (ids ?? _selection).ToHashSet();
        var regions = Document.Regions
            .Select(r =>
            {
                if (!targets.Contains(r.Id))
                    return r;
                var format = change(r.Format);
                CheckFormat(format);
                return r with { Format = format };
            })
            .ToList();
        return Apply("Format", regions, _selection);
    }

    /// <summary>
    /// Replaces a region's content. Successive calls for the same region are merged into
    /// one undo step until <see cref="EndContentEditing"/> or any other edit.
    /// </summary>
    public bool SetContent(RegionId id, string content)
    {
        CheckContent(content);
        var index = IndexOf(id);
        if (index < 0 || Document.Regions[index].Content == content)
            return false;

        var regions = Document.Regions.ToList();
        regions[index] = regions[index] with { Content = content };

        if (_contentSession == id && _undo.Last is { } last)
        {
            // Keep the state from before the session started; record only the latest content.
            last.Value = last.Value with { After = regions, SelectionAfter = _selection.ToHashSet() };
            Commit(regions);
            return true;
        }

        var changed = Apply("Edit", regions, _selection);
        _contentSession = id;
        return changed;
    }

    /// <summary>New contents for several regions at once, as one undo step (Find and replace's Replace all).</summary>
    public bool ReplaceContents(IReadOnlyDictionary<RegionId, string> contents, string description)
    {
        foreach (var content in contents.Values)
            CheckContent(content);
        var regions = Document.Regions.Select(r => contents.TryGetValue(r.Id, out var content) ? r with { Content = content } : r).ToList();
        return Apply(description, regions, _selection);
    }

    /// <summary>Ends the current content editing session, so the next edit is a new undo step.</summary>
    public void EndContentEditing() => _contentSession = null;

    /// <summary>The region whose content is being typed (until <see cref="EndContentEditing"/>); null when none.</summary>
    public RegionId? ContentEditing => _contentSession;

    public bool Undo()
    {
        if (_undo.Last is not { } node)
            return false;
        _undo.RemoveLast();
        _redo.Push(node.Value);
        _contentSession = null;
        _selection = node.Value.SelectionBefore.Where(id => node.Value.Before.Any(r => r.Id == id)).ToHashSet();
        Commit(node.Value.Before, node.Value.PageBefore);
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPop(out var step))
            return false;
        _undo.AddLast(step);
        _contentSession = null;
        _selection = step.SelectionAfter.ToHashSet();
        Commit(step.After, step.PageAfter);
        return true;
    }

    /// <summary>Changes the paper size, orientation or margins; one undo step.</summary>
    /// <exception cref="ArgumentException">The page setup is not usable.</exception>
    public bool SetPageSetup(PageSetup page)
    {
        if (page.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(page));
        if (page == Document.PageSetup)
            return false;
        var regions = Document.Regions.ToList();
        _contentSession = null;
        _undo.AddLast(new Step("Page setup", regions, regions, _selection.ToHashSet(), _selection.ToHashSet())
        {
            PageBefore = Document.PageSetup,
            PageAfter = page,
        });
        if (_undo.Count > MaxUndoSteps)
            _undo.RemoveFirst();
        _redo.Clear();
        Commit(regions, page);
        return true;
    }

    // --- Internals ---

    private bool Update(RegionId id, string description, Func<Region, Region> change)
    {
        var index = IndexOf(id);
        if (index < 0)
            return false;
        var regions = Document.Regions.ToList();
        regions[index] = change(regions[index]);
        return Apply(description, regions, _selection);
    }

    // Records an undo step and applies it, unless nothing changed.
    private bool Apply(string description, IReadOnlyList<Region> after, IEnumerable<RegionId> selectionAfter)
    {
        var before = Document.Regions.ToList();
        var newSelection = selectionAfter.Where(id => after.Any(r => r.Id == id)).ToHashSet();
        _contentSession = null;
        if (before.SequenceEqual(after))
        {
            SetSelection(newSelection);
            return false;
        }

        _undo.AddLast(new Step(description, before, after, _selection.ToHashSet(), newSelection)
        {
            PageBefore = Document.PageSetup,
            PageAfter = Document.PageSetup,
        });
        if (_undo.Count > MaxUndoSteps)
            _undo.RemoveFirst();
        _redo.Clear();
        _selection = newSelection;
        Commit(after);
        return true;
    }

    /// <summary>
    /// Adds regions a plugin writes into a section of its own (inputs a newer plugin has), as part of
    /// the last edit like a section written again (see <see cref="Follow"/>).
    /// </summary>
    public bool AddGenerated(IReadOnlyList<Region> regions)
    {
        foreach (var region in regions)
        {
            CheckContent(region.Content);
            if (Exists(region.Id) || region.Generated is null)
                throw new ArgumentException("Only new regions of a plugin's section are added this way.", nameof(regions));
        }
        return regions.Count > 0 && Follow(Document.Regions.Concat(regions).ToList());
    }

    // A change that follows from the last edit (a plugin's section written again after its input
    // changed, or first written after it was inserted): it joins that edit's undo step, so undo
    // takes both back and redo brings both. With no edit to join (a worksheet just opened), or
    // just after an undo (a redo is waiting), it is no step at all, so it never stands between
    // the user and what undo or redo would do next.
    private bool Follow(IReadOnlyList<Region> after)
    {
        if (Document.Regions.SequenceEqual(after))
            return false;
        if (_redo.Count == 0 && _undo.Last is { } last)
            last.Value = last.Value with { After = after, SelectionAfter = _selection.Where(id => after.Any(r => r.Id == id)).ToHashSet() };
        Commit(after);
        return true;
    }

    private void Commit(IReadOnlyList<Region> regions, PageSetup? page = null)
    {
        Document.Replace(regions);
        if (page is not null)
            Document.PageSetup = page;
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SetSelection(HashSet<RegionId> selection)
    {
        if (selection.SetEquals(_selection))
            return;
        _selection = selection;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool Exists(RegionId id) => IndexOf(id) >= 0;

    private int IndexOf(RegionId id)
    {
        var regions = Document.Regions;
        for (var i = 0; i < regions.Count; i++)
        {
            if (regions[i].Id == id)
                return i;
        }
        return -1;
    }

    private static double Clamp(double value) => Math.Clamp(value, 0, WorksheetFile.MaxCoordinate);

    private static void CheckContent(string content)
    {
        if (content.Length > WorksheetFile.MaxContentLength)
            throw new ArgumentException($"Region content is limited to {WorksheetFile.MaxContentLength} characters.", nameof(content));
    }

    private static void CheckPlot(PlotData? plot)
    {
        if (plot?.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(plot));
    }

    private static void CheckSketch(SketchData? sketch)
    {
        if (sketch?.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(sketch));
    }

    private static void CheckSolver(SolverData? solver)
    {
        if (solver?.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(solver));
    }

    private static void CheckTable(TableData? table)
    {
        if (table?.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(table));
    }

    private static void CheckFormat(RegionFormat format)
    {
        if (format.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(format));
    }

    private static void CheckSize(double? size, string name)
    {
        if (size is { } value && (!double.IsFinite(value) || value < 1 || value > WorksheetFile.MaxCoordinate))
            throw new ArgumentOutOfRangeException(name, $"Sizes must be 1 to {WorksheetFile.MaxCoordinate}.");
    }

    // One undo step: the regions and selection before and after it. Regions are immutable,
    // so a step keeps references, not copies.
    private sealed record Step(
        string Description,
        IReadOnlyList<Region> Before,
        IReadOnlyList<Region> After,
        IReadOnlySet<RegionId> SelectionBefore,
        IReadOnlySet<RegionId> SelectionAfter)
    {
        public required PageSetup PageBefore { get; init; }

        public required PageSetup PageAfter { get; init; }
    }
}
