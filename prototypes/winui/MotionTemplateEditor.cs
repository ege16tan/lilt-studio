using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Lilt.MotionPrototype;

public sealed class MotionTemplateEditor : ContentControl
{
    private readonly Window owner;
    private readonly StackPanel rows = new() { Spacing = 8 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly List<NumberBox[]> fields = [];
    private bool updating;
    private bool busy;

    public MotionTemplate CurrentTemplate { get; private set; } = new(
        [new(0, -100, 25, -18, 0.8), new(0.24, 8, 0, 4, 1.12), new(0.5, 0, 0, 0, 1)]);
    public event EventHandler? TemplateChanged;

    public MotionTemplateEditor(Window owner)
    {
        this.owner = owner;
        MotionTemplate.VerifySampling();
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var root = new StackPanel { Spacing = 10 };
        Content = root;
        root.Children.Add(new TextBlock
        {
            Text = "Keyframes ab Einsatz des Worts oder der Zeile",
            TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(rows);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var add = new Button { Content = "Keyframe hinzufügen" };
        add.Click += (_, _) => AddFrame();
        var open = new Button { Content = "Vorlage öffnen …" };
        open.Click += async (_, _) => await WithPicker(OpenTemplate);
        var save = new Button { Content = "Vorlage speichern …" };
        save.Click += async (_, _) => await WithPicker(SaveTemplate);
        actions.Children.Add(add);
        actions.Children.Add(open);
        actions.Children.Add(save);
        root.Children.Add(actions);
        root.Children.Add(status);
        Populate();
    }

    private void Populate()
    {
        updating = true;
        rows.Children.Clear();
        fields.Clear();
        foreach (var frame in CurrentTemplate.Keyframes) AddRow(frame);
        updating = false;
        status.Text = "";
    }

    private void AddRow(MotionKeyframe frame)
    {
        var row = new Grid { ColumnSpacing = 8 };
        NumberBox[] inputs =
        [
            Number("Zeit (s)", frame.Seconds, 0, 60, 0.05),
            Number("X (px)", frame.X, -2000, 2000, 5),
            Number("Y (px)", frame.Y, -2000, 2000, 5),
            Number("Winkel (°)", frame.Angle, -3600, 3600, 5),
            Number("Größe (×)", frame.Scale, 0.05, 8, 0.05),
        ];
        for (int i = 0; i < inputs.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(inputs[i], i);
            row.Children.Add(inputs[i]);
            inputs[i].ValueChanged += (_, _) => { if (!updating) ApplyRows(); };
        }
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var remove = new Button { Content = "Entfernen", VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetName(remove, $"Keyframe bei {frame.Seconds:0.##} Sekunden entfernen");
        remove.Click += (_, _) =>
        {
            if (fields.Count == 1) { status.Text = "Mindestens ein Keyframe muss bleiben."; return; }
            fields.Remove(inputs);
            rows.Children.Remove(row);
            ApplyRows();
        };
        Grid.SetColumn(remove, inputs.Length);
        row.Children.Add(remove);
        fields.Add(inputs);
        rows.Children.Add(row);
    }

    private static NumberBox Number(string label, double value, double minimum, double maximum, double step)
    {
        var input = new NumberBox
        {
            Header = label, Minimum = minimum, Maximum = maximum, Value = value,
            SmallChange = step, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        };
        AutomationProperties.SetName(input, label);
        return input;
    }

    private bool ApplyRows()
    {
        try
        {
            CurrentTemplate = new MotionTemplate(fields.Select(row =>
                new MotionKeyframe(row[0].Value, row[1].Value, row[2].Value, row[3].Value, row[4].Value)));
        }
        catch (ArgumentException error)
        {
            status.Text = error.Message;
            return false;
        }
        status.Text = "";
        TemplateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void AddFrame()
    {
        if (!ApplyRows()) return;
        double next = CurrentTemplate.Keyframes[^1].Seconds + 0.25;
        if (fields.Count == MotionTemplate.MaximumKeyframes || next > 60)
        {
            status.Text = "Kein Platz für einen weiteren Keyframe am Ende der Vorlage.";
            return;
        }
        AddRow(new MotionKeyframe(next, 0, 0, 0, 1));
        ApplyRows();
    }

    private async Task WithPicker(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception error) { status.Text = error.Message; }
        finally { busy = false; }
    }

    private async Task OpenTemplate()
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(owner));
        picker.FileTypeFilter.Add(".json");
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        using var stream = File.OpenRead(file.Path);
        if (stream.Length > 128 * 1024) throw new InvalidDataException("Die Vorlagendatei ist zu groß.");
        var frames = await JsonSerializer.DeserializeAsync<MotionKeyframe[]>(stream)
            ?? throw new InvalidDataException("Die Datei enthält keine Keyframes.");
        CurrentTemplate = new MotionTemplate(frames);
        Populate();
        TemplateChanged?.Invoke(this, EventArgs.Empty);
        status.Text = $"Vorlage geladen: {file.Name}";
    }

    private async Task SaveTemplate()
    {
        if (!ApplyRows()) return;
        var snapshot = CurrentTemplate;
        var picker = new FileSavePicker { SuggestedFileName = "LILT-Vorlage" };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(owner));
        picker.FileTypeChoices.Add("LILT-Vorlage", [".json"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        string temporary = file.Path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                await JsonSerializer.SerializeAsync(stream, snapshot.Keyframes,
                    new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, file.Path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        status.Text = $"Vorlage gespeichert: {file.Name}";
    }
}
