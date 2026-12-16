using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using VisualControlsBinder.Inputs;
using VisualControlsBinder.Runtime;

namespace VisualControlsBinder.Planner;

internal static class ScriptEditor
{
    private const string Frame = """
        import vcp

        trigger = vcp.input("Trigger", "button")
        target = vcp.output("Target", "button")

        def on_frame(ctx):
            target.remap(trigger.value)
        """;
    private const string Step = """
        import vcp

        gain = vcp.setting("Gain", 1.0)

        def transform(value, ctx):
            return value * gain
        """;
    private const string Warning = "Python runs with your Windows permissions and can read or change files. Only run code you trust.";

    private static (Window, DockPanel, WrapPanel) Dialog(Window owner, string title)
    {
        var root = new DockPanel { Margin = new Thickness(16) };
        var w = new Window { Owner = owner, Title = title, Width = 810, Height = 620,
            MinWidth = 570, MinHeight = 410, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = root, ShowInTaskbar = false, FontFamily = owner.FontFamily };
        w.SetResourceReference(Control.BackgroundProperty, "WindowBackground");
        w.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        var bar = new WrapPanel { Margin = new Thickness(0,10,0,0) };
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        return (w,root,bar);
    }

    private static void Add(Panel parent, string label, Action click)
    {
        var button = new Button { Content = label, Margin = new Thickness(0,3,6,0), MinWidth = 70 };
        button.Click += (_,_) => click();
        parent.Children.Add(button);
    }

    private static void Top(DockPanel root, UIElement item)
    {
        DockPanel.SetDock(item,Dock.Top);
        root.Children.Add(item);
    }

    private static TextBlock Label(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,6,0,6) };

    private static RichTextBox Highlight(string code)
    {
        var paragraph = new Paragraph();
        int start = 0;
        foreach (Match m in Regex.Matches(code, @"#[^\r\n]*|'[^'\r\n]*'|""[^""\r\n]*""|\b(def|if|else|return|for|in|from|import|as|class|True|False|None|and|or|not)\b"))
        {
            paragraph.Inlines.Add(new Run(code[start..m.Index]));
            paragraph.Inlines.Add(new Run(m.Value) { Foreground = m.Value[0] switch {
                '#' => Brushes.LightGreen, '\'' or '"' => Brushes.Khaki, _ => Brushes.LightSkyBlue } });
            start = m.Index + m.Length;
        }
        paragraph.Inlines.Add(new Run(code[start..]));
        return new RichTextBox(new FlowDocument(paragraph)) { IsReadOnly = true, FontFamily = new FontFamily("Consolas"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Foreground = Brushes.White, Background = Brushes.Black };
    }

    public static bool Approve(Window owner, IEnumerable<RuntimeScript> scripts)
    {
        var (w,root,bar) = Dialog(owner, "Review Python scripts before running");
        Top(root, Label(Warning));
        var tabs = new TabControl();
        tabs.SetResourceReference(Control.BackgroundProperty, "PanelBackground");
        foreach (var s in scripts)
            tabs.Items.Add(new TabItem { Header = s.Name, Content = Highlight(s.Code + "\n\n# Settings\n" + System.Text.Json.JsonSerializer.Serialize(s.Settings)) });
        root.Children.Add(tabs);
        Add(bar,"Cancel", () => w.DialogResult = false);
        Add(bar,"Trust and run once", () => w.DialogResult = true);
        return w.ShowDialog() == true;
    }

    public static RuntimeScript[]? Manage(Window owner, Dictionary<string,string> devices, IReadOnlyList<RuntimeScript> initial, Func<string?> liveMessage)
    {
        var (w,root,bar) = Dialog(owner,"Python scripts");
        Top(root, Label("Plan scripts run together on Activate. For a single control, use Add Python in its route stack. Save your plan to keep changes."));
        var log = Label("");
        log.MaxHeight = 90;
        Top(root, log);
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_,_) => log.Text = liveMessage() ?? "Live log · Use print() in an active script to see its latest message here.";
        w.Closed += (_,_) => timer.Stop();
        timer.Start();
        var list = new ListBox { DisplayMemberPath = "Name" };
        foreach (var script in initial) list.Items.Add(script);
        root.Children.Add(list);
        void Open(int index)
        {
            if (Edit(w,index < 0 ? null : (RuntimeScript)list.Items[index],devices) is not { } result) return;
            if (index < 0) index = list.Items.Add(result);
            else list.Items[index] = result;
            list.SelectedIndex = index;
        }
        Add(bar,"New or import…", () => Open(-1));
        Add(bar,"Edit…", () => { if (list.SelectedIndex >= 0) Open(list.SelectedIndex); });
        Add(bar,"Remove from plan", () => { if (list.SelectedIndex >= 0) list.Items.RemoveAt(list.SelectedIndex); });
        Add(bar,"Cancel", () => w.DialogResult = false);
        Add(bar,"Save to plan", () => w.DialogResult = true);
        return w.ShowDialog() == true ? list.Items.Cast<RuntimeScript>().ToArray() : null;
    }

    public static RuntimeScript? Edit(Window owner, RuntimeScript? original, Dictionary<string,string>? devices)
    {
        bool stack = devices == null;
        var (w,root,bar) = Dialog(owner,stack ? "Python step" : "Plan script · Python or Gremlin");
        var name = new TextBox { Text = original?.Name ?? (stack ? "Transform" : "New script"), MaxLength = 100 };
        Top(root,name);
        Top(root, Label(stack ? "Return the new input value from transform(value, ctx). Use ctx.mode and ctx.dt for mode and elapsed seconds."
            : "Use on_frame(ctx) or import a Gremlin plugin with configurable inputs and vJoy outputs. Check settings after editing."));
        var status = Label("");
        status.MaxHeight = 100;
        DockPanel.SetDock(status,Dock.Bottom);
        root.Children.Add(status);
        var code = new TextBox { Text = original?.Code ?? (stack ? Step : Frame), AcceptsReturn = true,
            AcceptsTab = true, FontFamily = new FontFamily("Consolas"), FontSize = 14, VerticalContentAlignment = VerticalAlignment.Top,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var form = new StackPanel { Margin = new Thickness(10) };
        form.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        var tabs = new TabControl();
        tabs.SetResourceReference(Control.BackgroundProperty, "PanelBackground");
        var preview = new TabItem { Header = "Preview" };
        var settings = new TabItem { Header = "Settings", Content = new ScrollViewer { Content = form } };
        tabs.Items.Add(new TabItem { Header = "Code", Content = code });
        tabs.Items.Add(preview);
        tabs.Items.Add(settings);
        root.Children.Add(tabs);
        string? checkedCode = null;
        RuntimeScript? result = null;
        var save = new List<Action<RuntimeScript>>();
        RuntimeScript Read()
        {
            var s = new RuntimeScript(name.Text.Trim(),code.Text);
            foreach (var action in save) action(s);
            return s;
        }
        void Check()
        {
            if (checkedCode == code.Text) return;
            if (code.Text.Length is 0 or > 100000) throw new InvalidDataException("Use 1 to 100,000 characters of Python.");
            using var host = new PythonWorker();
            var fields = host.Send(new { inspect = code.Text },name.Text,4000);
            var previous = save.Count == 0 ? original : Read();
            checkedCode = null;
            form.Children.Clear();
            save.Clear();
            foreach (var field in fields.EnumerateObject())
            {
                string key = field.Name;
                string type = field.Value[0].GetString()!;
                form.Children.Add(Label(key));
                if (type == "unavailable")
                    form.Children.Add(Label($"Optional {field.Value[2].GetString()} is unsupported and will stay disconnected."));
                else if (type == "selection")
                {
                    var options = field.Value[1].EnumerateArray().Select(o => o.GetString()!).ToArray();
                    var choice = new ComboBox { ItemsSource = options, SelectedItem = previous?.Settings.GetValueOrDefault(key) ?? field.Value[2].GetString() };
                    if (choice.SelectedIndex < 0) choice.SelectedIndex = 0;
                    form.Children.Add(choice);
                    save.Add(s => s.Settings[key] = (string)choice.SelectedItem!);
                }
                else if (type is "input" or "output")
                {
                    if (stack) throw new InvalidDataException("Use a plan script for physical inputs or vJoy destinations.");
                    var kinds = field.Value[1].EnumerateArray().Select(k => k.GetString()!).Distinct().ToArray();
                    Port(form,save,key,type=="input",kinds,devices!,previous);
                }
                else
                {
                    var value = previous?.Settings.GetValueOrDefault(key) ?? field.Value[2].GetString()!;
                    if (type == "bool")
                    {
                        var toggle = new CheckBox { Content = "Enabled", IsChecked = bool.TryParse(value,out bool b) && b };
                        form.Children.Add(toggle);
                        save.Add(s => s.Settings[key] = (toggle.IsChecked == true).ToString());
                    }
                    else
                    {
                        var box = new TextBox { Text = value };
                        form.Children.Add(box);
                        save.Add(s => s.Settings[key] = box.Text);
                    }
                }
            }
            if (save.Count == 0) form.Children.Add(Label("No configurable settings."));
            checkedCode = code.Text;
            status.Text = "Syntax checked. No code was run.";
        }
        void Attempt(Action action)
        {
            try { action(); }
            catch (Exception ex) { status.Text = ex.Message; }
        }
        tabs.SelectionChanged += (_,e) => {
            if (e.OriginalSource != tabs) return;
            if (tabs.SelectedItem == preview) preview.Content = Highlight(code.Text);
            if (tabs.SelectedItem == settings) Attempt(Check);
        };
        code.TextChanged += (_,_) => status.Text = "";
        Add(bar,"Import .py…", () => Attempt(() => {
            var picker = new OpenFileDialog { Filter = "Python script|*.py" };
            if (picker.ShowDialog(w) != true) return;
            var source = File.ReadAllText(picker.FileName);
            original = null;
            checkedCode = null;
            save.Clear();
            name.Text = Path.GetFileName(picker.FileName);
            code.Text = source;
            tabs.SelectedIndex = 0;
            Check();
            tabs.SelectedItem = settings;
        }));
        Add(bar,"Check settings", () => Attempt(() => { Check(); tabs.SelectedItem = settings; }));
        RuntimeScript Collect()
        {
            bool changed = checkedCode != code.Text;
            Check();
            if (changed && save.Count > 0 && tabs.SelectedItem != settings)
            {
                tabs.SelectedItem = settings;
                throw new InvalidDataException("Review these settings before continuing.");
            }
            var script = Read();
            if (script.Name.Length is 0 or > 100) throw new InvalidDataException("Enter a short script name.");
            return script;
        }
        Add(bar,"Test…", () => Attempt(() => {
            var s = Collect();
            if (!Approve(w,[s])) return;
            using var host = new PythonWorker();
            host.Load(0,s,stack);
            var values = s.Inputs.ToDictionary(p => p.Key,p => p.Value.Input.StartsWith("hat") ? -1d : 1d);
            object request = stack ? new { id=0,mode="Default",dt=0.004,value=0.5 } : new { id=0,mode="Default",dt=0.004,values };
            status.Text = "Simulated frame · " + host.Send(request,s.Name).GetRawText() + "  " + host.LastMessage;
        }));
        Add(bar,"Cancel", () => w.DialogResult = false);
        Add(bar,"Save script", () => Attempt(() => { result = Collect(); w.DialogResult = true; }));
        return w.ShowDialog() == true ? result : null;
    }

    private static void Port(Panel form,List<Action<RuntimeScript>> save,string key,bool input,string[] kinds,
        Dictionary<string,string> devices,RuntimeScript? previous)
    {
        var row = new WrapPanel();
        form.Children.Add(row);
        var source = previous?.Inputs.GetValueOrDefault(key);
        var target = previous?.Outputs.GetValueOrDefault(key);
        var old = source == null ? null : PythonWorker.InputPort(source);
        var slots = input ? new Dictionary<string,string>(devices) :
            Enumerable.Range(1,16).ToDictionary(i => i.ToString(),i => $"vJoy {i}");
        if (input && source != null) slots.TryAdd(source.DeviceSlot,source.DeviceSlot);
        var device = new ComboBox { ItemsSource = slots, DisplayMemberPath="Value", SelectedValuePath="Key", Width=280,
            SelectedValue = input ? source?.DeviceSlot ?? slots.Keys.FirstOrDefault() : (target?.DeviceId ?? 1).ToString() };
        var kind = new ComboBox { ItemsSource=kinds, Width=100, SelectedIndex=Array.IndexOf(kinds,
            old?[1] as string ?? target?.Kind.ToString().ToLowerInvariant() ?? kinds[0]) };
        if (kind.SelectedIndex < 0) kind.SelectedIndex = 0;
        var index = new ComboBox { Width=150 };
        void Load()
        {
            string k = (string)kind.SelectedItem;
            index.ItemsSource = Enumerable.Range(1,k=="axis" ? 8 : k=="hat" ? 4 : 128)
                .Select(i => k=="axis" ? InputSignal.Axis(i).Token.ToUpperInvariant() : $"{k} {i}").ToArray();
            index.SelectedIndex = 0;
        }
        Load();
        index.SelectedIndex = Math.Min(index.Items.Count,(int?)old?[2] ?? target?.Index ?? 1)-1;
        kind.SelectionChanged += (_,_) => Load();
        row.Children.Add(device);
        row.Children.Add(kind);
        row.Children.Add(index);
        save.Add(s => {
            if (device.SelectedValue is not string slot) throw new InvalidDataException("Add a controller to the plan first.");
            int i = index.SelectedIndex+1;
            string k = (string)kind.SelectedItem;
            if (input) s.Inputs[key] = new RuntimeSource(slot,k=="axis" ? InputSignal.Axis(i).Token : k+i);
            else s.Outputs[key] = new RuntimeOutput(int.Parse(slot),Enum.Parse<RuntimeOutputKind>(k,true),i);
        });
    }
}
