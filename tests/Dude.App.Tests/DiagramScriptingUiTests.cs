using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Cli;
using Dude.Core.Instance;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Diagram scripting from the command line (docs/diagram-scripting.md): a launch names a model file and a diagram, DUDE
/// shows that diagram and saves it as a PNG image, in the running window or at start-up.
/// </summary>
public class DiagramScriptingUiTests
{
    private static string T(string key) => Localization.Loc.Instance[key];

    private static void Launch(string folder, params string[] args)
    {
        using var second = SingleInstance.Acquire(folder, args);
        second.IsPrimary.ShouldBeFalse("DUDE is already running");
    }

    /// <summary>A model file with a table on two diagrams, "Main" and "Orders".</summary>
    private static string ShopModel(Harness h)
    {
        var model = new DataModel { Name = "shop" };
        var schema = new ModelSchema { Name = "shop" };
        model.Schemas.Add(schema);
        var orders = ModelEditing.AddTable(model, schema, "orders");
        ModelEditing.AddColumn(model, orders);
        model.Diagrams.Clear();
        model.Diagrams.Add(new ModelDiagram { Name = "Main" });
        model.Diagrams.Add(new ModelDiagram { Name = "Orders", Figures = [new DiagramFigure { Kind = FigureKind.Table, ObjectId = orders.Id, X = 40, Y = 40 }] });
        var path = Path.Combine(h.Root, "shop" + ModelFile.Extension);
        ModelFile.Save(model, path);
        return path;
    }

    private static bool IsPng(string path) =>
        File.Exists(path) && File.ReadAllBytes(path).AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 });

    /// <summary>An image's width and height, from its PNG header.</summary>
    private static (int Width, int Height) Size(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)));
    }

    private static bool Said(Harness h, string message) => h.Services.Notifications.History.Any(n => n.Group == "command-line" && n.Message == message);

    [AvaloniaFact]
    [Feature("EXTN-0056", "MODL-0010")]
    public async Task A_launch_shows_a_diagram_of_a_model_and_saves_it_as_an_image()
    {
        using var h = new Harness();
        var folder = Path.Combine(h.Root, "instance");
        using var primary = SingleInstance.Acquire(folder, []);
        h.ViewModel.AttachCommandLine(new CommandLineOptions(), primary);
        var file = ShopModel(h);

        // "dude shop.dudemodel --diagram orders" opens the model on that diagram.
        Launch(folder, file, "--diagram", "orders");
        await Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel { SelectedPage: DiagramViewModel { Diagram.Name: "Orders" } }, "the Orders diagram");
        h.Screenshot("diagram-scripting");

        // "--export-png" saves it; without --diagram, the model's first diagram.
        var first = Path.Combine(h.Root, "first.png");
        Launch(folder, file, "--export-png", first);
        await Until(() => IsPng(first), "the first diagram's image");
        Said(h, Localization.Loc.Instance.Format("Model.Exported", first)).ShouldBeTrue();
        ((ModelDocumentViewModel)h.ViewModel.Factory.ActiveDocument!).SelectedPage.ShouldBeOfType<DiagramViewModel>().Diagram.Name.ShouldBe("Main");
        h.ViewModel.Factory.OpenDocuments.OfType<ModelDocumentViewModel>().Count().ShouldBe(1, "the open model is reused");

        // Without a file, the model in front is meant.
        var orders = Path.Combine(h.Root, "orders.png");
        Launch(folder, "--diagram", "Orders", "--export-png", orders);
        await Until(() => IsPng(orders), "the Orders image");
        var (width, height) = Size(orders);
        width.ShouldBeGreaterThanOrEqualTo(180, "the Orders diagram shows its table");
        height.ShouldBeGreaterThanOrEqualTo(60);
        File.Copy(orders, Path.Combine(Harness.RepoRoot, "artifacts", "screenshots", "diagram-scripting-orders.png"), true);

        // Mistakes are reported: a diagram the model lacks, a model without diagrams, no model at all.
        Launch(folder, file, "--diagram", "Nowhere");
        await Until(() => Said(h, Localization.Loc.Instance.Format("CommandLine.NoDiagram", "Nowhere", "shop")), "the missing diagram");
        var bare = Path.Combine(h.Root, "bare" + ModelFile.Extension);
        ModelFile.Save(new DataModel { Name = "bare", Diagrams = [] }, bare);
        Launch(folder, bare, "--export-png", Path.Combine(h.Root, "bare.png"));
        await Until(() => Said(h, Localization.Loc.Instance.Format("CommandLine.NoDiagrams", "bare")), "a model without diagrams");
        File.Exists(Path.Combine(h.Root, "bare.png")).ShouldBeFalse();
        Launch(folder, "--close-tabs");
        await Until(() => h.ViewModel.Factory.OpenDocuments.Count == 0, "every tab to close");
        Launch(folder, "--diagram", "Orders");
        await Until(() => Said(h, T("CommandLine.NoModel")), "no model");
    }

    [AvaloniaFact]
    [Feature("EXTN-0056")]
    public async Task The_start_up_command_line_exports_a_diagram_and_quits()
    {
        using var h = new Harness();
        var file = ShopModel(h);
        var image = Path.Combine(h.Root, "start.png");
        var closed = false;
        h.Window.Closed += (_, _) => closed = true;
        h.ViewModel.AttachCommandLine(CommandLineParser.Parse([file, "--diagram", "Orders", "--export-png", image, "--quit"]).Options, null);
        await Until(() => IsPng(image) && closed, "the image and the exit");
    }
}
