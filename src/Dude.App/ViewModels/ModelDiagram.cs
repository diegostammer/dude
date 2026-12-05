using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;

namespace Dude.App.ViewModels;

/// <summary>What a press on the diagram does.</summary>
public enum DiagramTool
{
    Select,
    Hand,
    Eraser,
    Table,
    View,
    RoutineGroup,
    Layer,
    Note,
    Label,
    Shape,
    Image,
    OneToOne,
    OneToMany,
    OneToOneIdentifying,
    OneToManyIdentifying,
    ManyToMany,
    ExistingColumns,
}

/// <summary>
/// One diagram of a model: its scene, the tool in use, the selection and what the pointer does with them (move, create,
/// relate, erase), zoom, the viewport the navigator shows, and markers.
/// </summary>
public sealed partial class DiagramViewModel : ObservableObject
{
    private readonly ModelDocumentViewModel _document;
    private (double X, double Y)? _dragFrom;
    private bool _dragRecorded;
    private DiagramFigure? _relateFrom;

    public DiagramViewModel(ModelDocumentViewModel document, ModelDiagram diagram)
    {
        _document = document;
        Diagram = diagram;
    }

    public ModelDiagram Diagram { get; }

    public string Name => Diagram.Name;

    private DataModel Model => _document.Model;

    /// <summary>What the canvas draws.</summary>
    public IReadOnlyList<ScenePrimitive> Scene { get; private set; } = [];

    /// <summary>Raised when the scene changed (the canvas and navigator redraw).</summary>
    public event EventHandler? SceneChanged;

    /// <summary>Raised to scroll the canvas so that the point is at its top left (markers, navigator).</summary>
    public event EventHandler<(double X, double Y)>? ScrollRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint))]
    public partial DiagramTool Tool { get; set; }

    partial void OnToolChanged(DiagramTool value)
    {
        _relateFrom = null;
        foreach (var name in Enum.GetNames<DiagramTool>())
        {
            OnPropertyChanged("Is" + name);
        }
    }

    // One bool per tool for the tool bar's toggle buttons.
    public bool IsSelect { get => Tool == DiagramTool.Select; set => Pick(DiagramTool.Select, value); }

    public bool IsHand { get => Tool == DiagramTool.Hand; set => Pick(DiagramTool.Hand, value); }

    public bool IsEraser { get => Tool == DiagramTool.Eraser; set => Pick(DiagramTool.Eraser, value); }

    public bool IsTable { get => Tool == DiagramTool.Table; set => Pick(DiagramTool.Table, value); }

    public bool IsView { get => Tool == DiagramTool.View; set => Pick(DiagramTool.View, value); }

    public bool IsRoutineGroup { get => Tool == DiagramTool.RoutineGroup; set => Pick(DiagramTool.RoutineGroup, value); }

    public bool IsLayer { get => Tool == DiagramTool.Layer; set => Pick(DiagramTool.Layer, value); }

    public bool IsNote { get => Tool == DiagramTool.Note; set => Pick(DiagramTool.Note, value); }

    public bool IsLabel { get => Tool == DiagramTool.Label; set => Pick(DiagramTool.Label, value); }

    public bool IsShape { get => Tool == DiagramTool.Shape; set => Pick(DiagramTool.Shape, value); }

    public bool IsImage { get => Tool == DiagramTool.Image; set => Pick(DiagramTool.Image, value); }

    public bool IsOneToOne { get => Tool == DiagramTool.OneToOne; set => Pick(DiagramTool.OneToOne, value); }

    public bool IsOneToMany { get => Tool == DiagramTool.OneToMany; set => Pick(DiagramTool.OneToMany, value); }

    public bool IsOneToOneIdentifying { get => Tool == DiagramTool.OneToOneIdentifying; set => Pick(DiagramTool.OneToOneIdentifying, value); }

    public bool IsOneToManyIdentifying { get => Tool == DiagramTool.OneToManyIdentifying; set => Pick(DiagramTool.OneToManyIdentifying, value); }

    public bool IsManyToMany { get => Tool == DiagramTool.ManyToMany; set => Pick(DiagramTool.ManyToMany, value); }

    public bool IsExistingColumns { get => Tool == DiagramTool.ExistingColumns; set => Pick(DiagramTool.ExistingColumns, value); }

    private void Pick(DiagramTool tool, bool on) => Tool = on ? tool : DiagramTool.Select;

    /// <summary>What to do next with the tool in use, shown under the tool bar.</summary>
    public string Hint => Tool switch
    {
        DiagramTool.Select => Loc.Instance["Model.Hint.Select"],
        DiagramTool.Hand => Loc.Instance["Model.Hint.Hand"],
        DiagramTool.Eraser => Loc.Instance["Model.Hint.Eraser"],
        >= DiagramTool.OneToOne => Loc.Instance[_relateFrom is null ? "Model.Hint.RelateChild" : "Model.Hint.RelateParent"],
        _ => Loc.Instance["Model.Hint.Place"],
    };

    [ObservableProperty]
    public partial double Zoom { get; set; } = 1;

    partial void OnZoomChanged(double value) => SceneChanged?.Invoke(this, EventArgs.Empty);

    public static double MinZoom => 0.25;

    public static double MaxZoom => 3;

    [RelayCommand]
    public void ZoomIn() => Zoom = Math.Min(MaxZoom, Math.Round(Zoom + 0.25, 2));

    [RelayCommand]
    public void ZoomOut() => Zoom = Math.Max(MinZoom, Math.Round(Zoom - 0.25, 2));

    [RelayCommand]
    public void ZoomReset() => Zoom = 1;

    /// <summary>The part of the diagram the canvas shows (diagram units), for the navigator.</summary>
    public (double X, double Y, double Width, double Height) Viewport { get; private set; }

    public void SetViewport(double x, double y, double width, double height)
    {
        Viewport = (x, y, width, height);
        SceneChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Scrolls so that the diagram point is at the canvas' top left.</summary>
    public void ScrollTo(double x, double y) => ScrollRequested?.Invoke(this, (Math.Max(0, x), Math.Max(0, y)));

    // ---- Selection and hover ----------------------------------------------------------------------

    public HashSet<string> Selected { get; } = new(StringComparer.Ordinal);

    /// <summary>The selected figure's properties, for the properties palette (one figure selected).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProperties))]
    public partial FigurePropertiesViewModel? Properties { get; set; }

    public bool HasProperties => Properties is not null;

    private SceneState _state = new();

    private DiagramFigure? Figure(string id) => Diagram.Figures.FirstOrDefault(f => f.Id == id);

    private void Select(DiagramFigure? figure, bool add = false)
    {
        if (!add)
        {
            Selected.Clear();
        }

        if (figure is not null)
        {
            Selected.Add(figure.Id);
        }

        Properties = Selected.Count == 1 && Figure(Selected.First()) is { } one ? new FigurePropertiesViewModel(_document, this, one) : null;
        Refresh();
    }

    /// <summary>Selects every figure (Ctrl+A).</summary>
    [RelayCommand]
    public void SelectAll()
    {
        Selected.Clear();
        Selected.UnionWith(Diagram.Figures.Select(f => f.Id));
        Properties = null;
        Refresh();
    }

    /// <summary>Redraws the scene from the model.</summary>
    public void Refresh()
    {
        Selected.RemoveWhere(id => Figure(id) is null);
        DiagramScene.Fit(Model, Diagram, OtherModel);
        Scene = DiagramScene.Build(Model, Diagram, _state with { Selected = Selected, Grid = Model.Options.ShowGrid, Models = OtherModel });
        OnPropertyChanged(nameof(Hint));
        SceneChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Another model file a figure comes from (relative to this model's folder), loaded once.</summary>
    private DataModel? OtherModel(string file)
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_document.Path)!, file));
        if (!_others.TryGetValue(path, out var model))
        {
            try
            {
                model = File.Exists(path) ? ModelFile.Load(path) : null;
            }
            catch (InvalidDataException)
            {
                model = null;
            }

            _others[path] = model;
        }

        return model;
    }

    private readonly Dictionary<string, DataModel?> _others = new(StringComparer.Ordinal);

    // ---- The pointer ----------------------------------------------------------------------------

    /// <summary>A press at a diagram point: selects, starts a move, creates, relates or erases, by the tool.</summary>
    public async Task PressAsync(double x, double y, bool add = false)
    {
        var hit = DiagramScene.FigureAt(Diagram, x, y);
        switch (Tool)
        {
            case DiagramTool.Select:
                if (hit is null && DiagramScene.LineAt(DiagramScene.Lines(Model, Diagram), x, y) is { } line)
                {
                    _document.Edit(line.Child.Id);
                    Select(null);
                    return;
                }

                Select(hit, add);
                _dragFrom = hit is null ? null : (x, y);
                _dragRecorded = false;
                break;
            case DiagramTool.Hand:
                break;
            case DiagramTool.Eraser:
                if (hit is not null)
                {
                    _document.Change(Loc.Instance["Model.Erase"], () => ModelEditing.RemoveFigure(Diagram, hit));
                    Select(null);
                }

                break;
            case >= DiagramTool.OneToOne:
                await RelateAsync(hit).ConfigureAwait(true);
                break;
            default:
                await PlaceAsync(x, y).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>The pointer moved (with the button down when <paramref name="pressed"/>): moves the selection, or highlights what is under it.</summary>
    public void Move(double x, double y, bool pressed)
    {
        if (pressed && _dragFrom is { } from && Tool == DiagramTool.Select)
        {
            if (!_dragRecorded)
            {
                _document.Changing(Loc.Instance["Model.MoveFigures"]);
                _dragRecorded = true;
            }

            var snap = Model.Options.SnapToGrid ? Model.Options.GridSize : 0;
            foreach (var figure in Diagram.Figures.Where(f => Selected.Contains(f.Id)).ToList())
            {
                DiagramScene.Move(Diagram, figure, x - from.X, y - from.Y, snap);
            }

            _dragFrom = (x, y);
            Properties?.Reload();
            Refresh();
            return;
        }

        var figureHit = DiagramScene.FigureAt(Diagram, x, y);
        var lineHit = figureHit is null ? DiagramScene.LineAt(DiagramScene.Lines(Model, Diagram), x, y) : null;
        var state = _state with { HoverFigure = figureHit?.Id, HoverLine = lineHit is null ? null : (lineHit.Child.Id, lineHit.Key.Name) };
        if (state != _state)
        {
            _state = state;
            Refresh();
        }
    }

    /// <summary>The button went up: a move ends.</summary>
    public void Release()
    {
        if (_dragRecorded)
        {
            _document.Changed();
        }

        _dragFrom = null;
        _dragRecorded = false;
    }

    /// <summary>A double click opens the editor of the object under the pointer.</summary>
    public void Open(double x, double y)
    {
        if (DiagramScene.FigureAt(Diagram, x, y) is { ObjectId: { } id, ModelFile: null })
        {
            _document.Edit(id);
        }
    }

    /// <summary>A catalog object dropped at a point: it gets a figure there (once per diagram).</summary>
    public void Drop(string objectId, double x, double y)
    {
        var kind = Model.Find(objectId) switch
        {
            ModelTable => FigureKind.Table,
            ModelView => FigureKind.View,
            ModelRoutineGroup => FigureKind.RoutineGroup,
            ModelDataType => FigureKind.DataType,
            _ => (FigureKind?)null,
        };
        if (kind is null || Diagram.Figures.Any(f => f.ObjectId == objectId && f.ModelFile is null))
        {
            return;
        }

        var figure = new DiagramFigure { Kind = kind.Value, ObjectId = objectId, X = x, Y = y };
        _document.Change(Loc.Instance["Model.PlaceObject"], () => Diagram.Figures.Add(figure));
        Select(figure);
    }

    private ModelSchema SchemaForNew()
    {
        if (Model.Schemas.Count == 0)
        {
            Model.Schemas.Add(new ModelSchema { Name = _document.Sql.DefaultSchema });
        }

        // New objects go to the schema of the selected table, or the first schema.
        return Selected.Select(Figure).Select(f => f?.ObjectId is { } id ? Model.SchemaOf(id) : null).OfType<ModelSchema>().FirstOrDefault() ?? Model.Schemas[0];
    }

    private async Task PlaceAsync(double x, double y)
    {
        string? image = null;
        if (Tool == DiagramTool.Image)
        {
            if (await _document.AskPath(Loc.Instance["Model.ImageFile"], null).ConfigureAwait(true) is not { } path || !File.Exists(ModelPaths.Expand(path)))
            {
                Tool = DiagramTool.Select;
                return;
            }

            image = Convert.ToBase64String(await File.ReadAllBytesAsync(ModelPaths.Expand(path)).ConfigureAwait(true));
        }

        var tool = Tool;
        DiagramFigure? figure = null;
        _document.Change(Loc.Instance["Model.Figure." + tool], () =>
        {
            var schema = SchemaForNew();
            figure = tool switch
            {
                DiagramTool.Table => new DiagramFigure { Kind = FigureKind.Table, ObjectId = ModelEditing.AddTable(Model, schema).Id },
                DiagramTool.View => new DiagramFigure { Kind = FigureKind.View, ObjectId = ModelEditing.AddView(schema).Id },
                DiagramTool.RoutineGroup => new DiagramFigure { Kind = FigureKind.RoutineGroup, ObjectId = ModelEditing.AddRoutineGroup(schema).Id },
                DiagramTool.Layer => new DiagramFigure { Kind = FigureKind.Layer, Width = 400, Height = 300, Text = Loc.Instance["Model.Tool.Layer"] },
                DiagramTool.Note => new DiagramFigure { Kind = FigureKind.Note, Width = 160, Height = 80, Text = Loc.Instance["Model.Tool.Note"] },
                DiagramTool.Label => new DiagramFigure { Kind = FigureKind.Label, Width = 120, Height = 20, Text = Loc.Instance["Model.Tool.Label"] },
                DiagramTool.Shape => new DiagramFigure { Kind = FigureKind.Shape, Width = 120, Height = 80, Shape = "rounded" },
                _ => new DiagramFigure { Kind = FigureKind.Image, Width = 160, Height = 120, ImageData = image },
            };
            figure.X = DiagramScene.Snap(x, Model.Options.SnapToGrid ? Model.Options.GridSize : 0);
            figure.Y = DiagramScene.Snap(y, Model.Options.SnapToGrid ? Model.Options.GridSize : 0);
            if (tool == DiagramTool.Layer)
            {
                Diagram.Figures.Insert(0, figure); // layers lie behind what they hold
            }
            else
            {
                Diagram.Figures.Add(figure);
            }
        });
        Tool = DiagramTool.Select;
        Select(figure);
    }

    private async Task RelateAsync(DiagramFigure? hit)
    {
        if (hit is not { Kind: FigureKind.Table, ObjectId: { } id, ModelFile: null } || Model.Find(id) is not ModelTable table)
        {
            return;
        }

        if (_relateFrom is null)
        {
            _relateFrom = hit;
            Select(hit);
            return;
        }

        var child = (ModelTable)Model.Find(_relateFrom.ObjectId!)!;
        var childSchema = Model.SchemaOf(child.Id)!;
        var parentSchema = Model.SchemaOf(table.Id)!;
        var tool = Tool;
        if (tool == DiagramTool.ExistingColumns)
        {
            if (await _document.AskText(Loc.Instance["Model.ExistingColumns"], string.Join(", ", child.Columns.Where(c => !child.IsPrimary(c.Name)).Take(1).Select(c => c.Name))).ConfigureAwait(true) is { } text)
            {
                var columns = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var before = ModelFile.Copy(Model);
                if (ModelEditing.RelateExisting(Model, childSchema, child, columns, parentSchema, table) is null)
                {
                    _document.Status = Loc.Instance["Model.ColumnsDoNotMatch"];
                }
                else
                {
                    _document.History.Record(Loc.Instance["Model.Tool.ExistingColumns"], before);
                    _document.Changed();
                }
            }
        }
        else
        {
            var kind = tool switch
            {
                DiagramTool.OneToOne => RelationshipKind.OneToOne,
                DiagramTool.OneToMany => RelationshipKind.OneToMany,
                DiagramTool.OneToOneIdentifying => RelationshipKind.OneToOneIdentifying,
                DiagramTool.OneToManyIdentifying => RelationshipKind.OneToManyIdentifying,
                _ => RelationshipKind.ManyToMany,
            };
            ModelTable? link = null;
            _document.Change(Loc.Instance["Model.Tool." + tool], () => link = ModelEditing.Relate(Model, kind, childSchema, child, parentSchema, table));
            if (kind == RelationshipKind.ManyToMany && link is not null)
            {
                // The associative table goes between the two.
                var figure = new DiagramFigure { Kind = FigureKind.Table, ObjectId = link.Id, X = (_relateFrom.X + hit.X) / 2, Y = Math.Max(_relateFrom.Y, hit.Y) + 160 };
                Diagram.Figures.Add(figure);
                _document.Changed();
            }
        }

        Tool = DiagramTool.Select;
        Select(null);
    }

    // ---- Arranging ------------------------------------------------------------------------------

    private List<DiagramFigure> SelectedFigures => [.. Diagram.Figures.Where(f => Selected.Contains(f.Id))];

    [RelayCommand]
    public void BringToFront() => ForSelected("Model.BringToFront", f => DiagramScene.BringToFront(Diagram, f));

    [RelayCommand]
    public void SendToBack() => ForSelected("Model.SendToBack", f => DiagramScene.SendToBack(Diagram, f));

    [RelayCommand]
    public void ToggleLock() => ForSelected("Model.Lock", f => f.Locked = !f.Locked);

    [RelayCommand]
    public void Group()
    {
        var group = DataModel.NewId();
        ForSelected("Model.Group", f => f.Group = group);
    }

    [RelayCommand]
    public void Ungroup() => ForSelected("Model.Ungroup", f => f.Group = null);

    /// <summary>Takes the selected figures off this diagram (their objects stay in the model).</summary>
    [RelayCommand]
    public void RemoveFromDiagram()
    {
        ForSelected("Model.RemoveFromDiagram", f => ModelEditing.RemoveFigure(Diagram, f));
        Select(null);
    }

    /// <summary>Deletes the selected objects from the model (every diagram loses them).</summary>
    [RelayCommand]
    public void DeleteFromModel()
    {
        var figures = SelectedFigures;
        _document.Change(Loc.Instance["Explorer.Delete"], () =>
        {
            foreach (var figure in figures)
            {
                if (figure.ObjectId is { } id && figure.ModelFile is null)
                {
                    ModelEditing.Delete(Model, id);
                }
                else
                {
                    ModelEditing.RemoveFigure(Diagram, figure);
                }
            }
        });
        Select(null);
    }

    /// <summary>Opens the editor of the selected object.</summary>
    [RelayCommand]
    public void EditSelected()
    {
        if (SelectedFigures.FirstOrDefault(f => f.ObjectId is not null && f.ModelFile is null) is { } figure)
        {
            _document.Edit(figure.ObjectId);
        }
    }

    private void ForSelected(string label, Action<DiagramFigure> apply)
    {
        var figures = SelectedFigures;
        if (figures.Count == 0)
        {
            return;
        }

        _document.Change(Loc.Instance[label], () => figures.ForEach(apply));
        Properties?.Reload();
    }

    [RelayCommand]
    public void AutoArrange() => _document.Change(Loc.Instance["Model.AutoArrange"], () => DiagramScene.AutoArrange(Model, Diagram));

    /// <summary>Places a figure of another model file's table (diagrams that combine models).</summary>
    [RelayCommand]
    public async Task AddFromOtherModel()
    {
        if (await _document.AskPath(Loc.Instance["Model.OtherModel"], Path.GetDirectoryName(_document.Path) + Path.DirectorySeparatorChar).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        var full = ModelPaths.Expand(path);
        var relative = Path.GetRelativePath(Path.GetDirectoryName(_document.Path)!, full);
        if (OtherModel(relative) is not { } other)
        {
            _document.Status = Loc.Instance.Format("Model.NotAModel", full);
            return;
        }

        _document.Change(Loc.Instance["Model.OtherModel"], () =>
        {
            var x = Viewport.X + 40;
            foreach (var (_, table) in other.AllTables().Where(t => !Diagram.Figures.Any(f => f.ModelFile == relative && f.ObjectId == t.Table.Id)))
            {
                Diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.Table, ObjectId = table.Id, ModelFile = relative, X = x, Y = Viewport.Y + 40 });
                x += 220;
            }
        });
    }

    // ---- Markers -------------------------------------------------------------------------------

    /// <summary>Bookmarks the viewport as marker <paramref name="number"/> (Ctrl+Shift+digit).</summary>
    public void SetMarker(int number)
    {
        _document.Change(Loc.Instance["Model.Marker"], () =>
        {
            Diagram.Markers.RemoveAll(m => m.Number == number);
            Diagram.Markers.Add(new DiagramMarker { Number = number, X = Viewport.X, Y = Viewport.Y, Zoom = Zoom });
        });
        _document.Status = Loc.Instance.Format("Model.MarkerSet", number);
    }

    /// <summary>Goes back to marker <paramref name="number"/> (its digit).</summary>
    public void GoToMarker(int number)
    {
        if (Diagram.Markers.FirstOrDefault(m => m.Number == number) is { } marker)
        {
            Zoom = marker.Zoom;
            ScrollTo(marker.X, marker.Y);
            _document.Status = Loc.Instance.Format("Model.MarkerGone", number);
        }
    }

    // ---- Export and print -----------------------------------------------------------------------

    private (double X, double Y, double Width, double Height) Bounds => DiagramScene.Bounds(Diagram);

    private IReadOnlyList<ScenePrimitive> PlainScene => DiagramScene.Build(Model, Diagram, new SceneState { Models = OtherModel });

    private async Task ExportAsync(string extension, Action<string> write)
    {
        var suggested = Path.ChangeExtension(_document.Path, null) + "-" + Diagram.Name.Replace(' ', '-') + extension;
        if (await _document.AskPath(Loc.Instance["Model.ExportTo"], suggested).ConfigureAwait(true) is { } path)
        {
            var full = ModelPaths.Expand(path);
            write(full);
            _document.Status = Loc.Instance.Format("Model.Exported", full);
        }
    }

    [RelayCommand]
    public Task ExportSvg() => ExportAsync(".svg", path => File.WriteAllText(path, DiagramExport.Svg(PlainScene, Bounds)));

    [RelayCommand]
    public Task ExportPdf() => ExportAsync(".pdf", path => File.WriteAllBytes(path, DiagramExport.Pdf(PlainScene, Bounds, Diagram.Name)));

    [RelayCommand]
    public Task ExportPostScript() => ExportAsync(".eps", path => File.WriteAllText(path, DiagramExport.PostScript(PlainScene, Bounds, Diagram.Name)));

    [RelayCommand]
    public Task ExportPng() => ExportAsync(".png", SavePng);

    /// <summary>Writes the diagram as a PNG image (the command line's --export-png).</summary>
    public void SavePng(string path) => Controls.SceneDrawing.Png(PlainScene, Bounds, path);

    /// <summary>Prints the diagram to a PDF that fits it on A4 pages (as DUDE prints scripts).</summary>
    [RelayCommand]
    public Task Print() => ExportAsync(".print.pdf", path => Services.DiagramPrinter.Print(PlainScene, Bounds, Diagram.Name, path));

    /// <summary>Copies the diagram as SVG.</summary>
    [RelayCommand]
    public void CopySvg()
    {
        _document.CopyText(DiagramExport.Svg(PlainScene, Bounds));
        _document.Status = Loc.Instance["Model.Copied"];
    }

}

/// <summary>The properties palette: the selected figure's text, colour, place, size, font, shape and lock.</summary>
public sealed class FigurePropertiesViewModel(ModelDocumentViewModel document, DiagramViewModel diagram, DiagramFigure figure) : ObservableObject
{
    public void Reload() => OnPropertyChanged(string.Empty);

    private void Set<T>(T current, T value, Action<T> apply)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            document.Change(Loc.Instance["Model.FigureProperties"], () => apply(value));
            diagram.Refresh();
        }
    }

    public string Kind => Loc.Instance["Model.Figure." + figure.Kind];

    /// <summary>Drawings have text; model objects show their own names.</summary>
    public bool HasText => figure.ObjectId is null && figure.Kind != FigureKind.Image;

    public bool IsShape => figure.Kind == FigureKind.Shape;

    public string Text { get => figure.Text ?? string.Empty; set => Set(figure.Text, value.Length == 0 ? null : value, v => figure.Text = v); }

    public string Color { get => figure.Color ?? string.Empty; set => Set(figure.Color, value.Trim().Length == 0 ? null : ModelOptionsViewModel.Colour(value, figure.Color ?? "#FFFFFF"), v => figure.Color = v); }

    public decimal X { get => (decimal)figure.X; set => Set(figure.X, (double)value, v => figure.X = v); }

    public decimal Y { get => (decimal)figure.Y; set => Set(figure.Y, (double)value, v => figure.Y = v); }

    public decimal Width { get => (decimal)figure.Width; set => Set(figure.Width, Math.Max(10, (double)value), v => figure.Width = v); }

    public decimal Height { get => (decimal)figure.Height; set => Set(figure.Height, Math.Max(10, (double)value), v => figure.Height = v); }

    public string FontFamily { get => figure.FontFamily ?? string.Empty; set => Set(figure.FontFamily, value.Trim().Length == 0 ? null : value.Trim(), v => figure.FontFamily = v); }

    public decimal FontSize { get => (decimal)(figure.FontSize ?? document.Model.Options.FontSize); set => Set(figure.FontSize, (double?)value, v => figure.FontSize = v); }

    public IReadOnlyList<Choice<string>> Shapes { get; } = [.. new[] { "rectangle", "rounded", "ellipse" }.Select(n => new Choice<string>(n, Loc.Instance["Model.Shape." + n]))];

    public string Shape { get => figure.Shape ?? "rectangle"; set => Set(figure.Shape, value, v => figure.Shape = v); }

    public bool Locked { get => figure.Locked; set => Set(figure.Locked, value, v => figure.Locked = v); }
}

/// <summary>Paths typed in prompts may start with ~ for the home folder.</summary>
public static class ModelPaths
{
    public static string Expand(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var text = path.Trim();
        return Path.GetFullPath(text.StartsWith('~') ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + text[1..] : text);
    }
}
