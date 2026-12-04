using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;

internal static class Program
{
    const string Title = "LaunchFlow credential-free MainTabs regression";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    static void Require(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    static void Save(string path, object value)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Json));
        File.Move(path + ".tmp", path, true);
    }

    // The observer is MTA; only the separate, owned host creates WPF objects.
    [MTAThread]
    static int Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "--host")
        {
            int code = 2;
            var thread = new Thread(() => { try { Host(args[1], args[2], args[3]); code = 0; } catch (Exception error) { Save(Path.Combine(args[3], "host-error.json"), new { type = error.GetType().FullName, detail = error.ToString() }); code = 2; } });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start(); thread.Join(); return code;
        }
        if (args.Length != 3) { Console.Error.WriteLine("Usage: MainTabsAccessibility <MainWindow.xaml> <App.xaml> <new-result-directory>"); return 2; }
        return Observe(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
    }

    static TabControl ReadTabs(string source)
    {
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var main = XDocument.Load(source).Descendants(p + "TabControl").Single(e => (string?)e.Attribute(x + "Name") == "MainTabs");
        var extracted = new XElement(p + "TabControl", new XAttribute(XNamespace.Xmlns + "x", x.NamespaceName),
            new XElement(main.Element(p + "TabControl.Template")!));
        var containers = main.Element(p + "TabControl.ItemContainerStyle");
        if (containers != null) extracted.Add(new XElement(containers));
        return (TabControl)XamlReader.Parse(extracted.ToString());
    }

    static void Host(string source, string appSource, string root)
    {
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var app = new Application();
        var applicationResources = XDocument.Load(appSource).Root!.Element(presentation + "Application.Resources")!;
        var dictionary = new XElement(presentation + "ResourceDictionary",
            new XAttribute(XNamespace.Xmlns + "x", xaml.NamespaceName), applicationResources.Elements().Select(e => new XElement(e)));
        app.Resources = (ResourceDictionary)XamlReader.Parse(dictionary.ToString());
        var mainSource = XDocument.Load(source).Root!;
        var fieldStyleSource = mainSource.Element(presentation + "Window.Resources")!.Elements(presentation + "Style")
            .Single(e => (string?)e.Attribute(xaml + "Key") == "FieldLabel");
        var fieldStyleElement = new XElement(fieldStyleSource);
        fieldStyleElement.SetAttributeValue(XNamespace.Xmlns + "x", xaml.NamespaceName);
        var fieldStyle = (Style)XamlReader.Parse(fieldStyleElement.ToString());
        var settingsSource = mainSource.Descendants(presentation + "TabControl")
            .Single(e => (string?)e.Attribute(xaml + "Name") == "SettingsTabs");
        var settingsResources = new XElement(presentation + "ResourceDictionary",
            new XAttribute(XNamespace.Xmlns + "x", xaml.NamespaceName),
            settingsSource.Element(presentation + "TabControl.Resources")!.Elements().Select(e => new XElement(e)));
        // Expected typography comes from the unchanged application/child style contracts,
        // never from the replacement MainTabs container style or its rendered values.
        static object SetterValue(Style style, DependencyProperty property) =>
            style.Setters.OfType<Setter>().Single(s => s.Property == property).Value;
        int expectedWeight = ((FontWeight)SetterValue((Style)app.Resources[typeof(TabItem)], Control.FontWeightProperty)).ToOpenTypeWeight();
        string expectedLabelColor = ((Brush)SetterValue(fieldStyle, TextBlock.ForegroundProperty)).ToString();
        string expectedEditorColor = ((Brush)SetterValue((Style)app.Resources[typeof(TextBox)], Control.ForegroundProperty)).ToString();
        var win = new Window { Title = Title, Width = 700, Height = 500, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FontFamily = new FontFamily((string)mainSource.Attribute("FontFamily")!),
            FontSize = double.Parse((string)mainSource.Attribute("FontSize")!, System.Globalization.CultureInfo.InvariantCulture),
            Foreground = (Brush)new BrushConverter().ConvertFromString((string)mainSource.Attribute("Foreground")!)! };
        var shell = new DockPanel();
        var anchor = new Button { Content = "Navigation anchor", Height = 40 };
        DockPanel.SetDock(anchor, Dock.Top); shell.Children.Add(anchor);
        var tabs = ReadTabs(source);
        AutomationProperties.SetAutomationId(tabs, "MainTabs");
        var content = new StackPanel();
        var list = new ListBox { Height = 100 };
        AutomationProperties.SetAutomationId(list, "WorkflowList");
        list.Items.Add("First synthetic website"); list.Items.Add("Selected synthetic website"); list.SelectedIndex = 1;
        var editorSource = new XElement(mainSource.Descendants(presentation + "TextBox")
            .Single(e => (string?)e.Attribute(xaml + "Name") == "NameBox"));
        editorSource.SetAttributeValue(XNamespace.Xmlns + "x", xaml.NamespaceName);
        var editor = (TextBox)XamlReader.Parse(editorSource.ToString());
        editor.Text = "Selected synthetic website";
        var label = new TextBlock { Text = "Name", Style = fieldStyle };
        AutomationProperties.SetAutomationId(label, "NameLabel");
        AutomationProperties.SetAutomationId(editor, "NameBox");
        content.Children.Add(list); content.Children.Add(label); content.Children.Add(editor);
        var settings = new StackPanel();
        var settingsLabel = new TextBlock { Text = "Synthetic settings", Style = fieldStyle };
        settings.Children.Add(settingsLabel);
        var nested = new TabControl { Height = 180, TabStripPlacement = Dock.Left,
            Resources = (ResourceDictionary)XamlReader.Parse(settingsResources.ToString()) };
        AutomationProperties.SetAutomationId(nested, "SettingsTabs");
        var nestedContent = new StackPanel();
        var nestedLabel = new TextBlock { Text = "Nested setting", Style = fieldStyle };
        var nestedEditor = new TextBox { Text = "Synthetic settings" };
        AutomationProperties.SetAutomationId(nestedEditor, "SettingsEditor");
        nestedContent.Children.Add(nestedLabel); nestedContent.Children.Add(nestedEditor);
        nested.Items.Add(new TabItem { Header = "General", Content = nestedContent });
        nested.Items.Add(new TabItem { Header = "Other", Content = new TextBlock { Text = "Other settings" } });
        nested.SelectedIndex = 0;
        settings.Children.Add(nested);
        int expectedNestedWeight = ((FontWeight)SetterValue((Style)nested.Resources[typeof(TabItem)], Control.FontWeightProperty)).ToOpenTypeWeight();
        tabs.Items.Add(new TabItem { Header = "Websites", Content = content });
        tabs.Items.Add(new TabItem { Header = "Settings", Content = settings });
        shell.Children.Add(tabs); win.Content = shell;
        bool keyboardSafe = true, hitTestSafe = true;
        void Proof(string stage)
        {
            win.UpdateLayout();
            var selected = (FrameworkElement)tabs.SelectedContent;
            var presenter = (FrameworkElement)tabs.Template.FindName("PART_SelectedContentHost", tabs);
            // Locate the border independently of whether the template has a Grid.
            DependencyObject cursor = presenter;
            while (cursor is not Border) cursor = VisualTreeHelper.GetParent(cursor);
            var border = (Border)cursor;
            Point origin = selected.TranslatePoint(new Point(), border);
            bool layout = Math.Abs(origin.X - border.BorderThickness.Left) < 0.1 &&
                Math.Abs(origin.Y - border.BorderThickness.Top) < 0.1 &&
                Math.Abs(selected.ActualWidth - (border.ActualWidth - border.BorderThickness.Left - border.BorderThickness.Right)) < 0.1;
            DependencyObject? FindItemsHost(DependencyObject node)
            {
                if (node is System.Windows.Controls.Primitives.TabPanel panel && ReferenceEquals(panel.TemplatedParent, tabs)) return node;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                {
                    var found = FindItemsHost(VisualTreeHelper.GetChild(node, i));
                    if (found != null) return found;
                }
                return null;
            }
            var headerPanel = FindItemsHost(tabs) as FrameworkElement;
            // Zero-height, transparent headers have no visible row even if their children retain desired sizes.
            layout &= headerPanel == null || (headerPanel.Height == 0 && headerPanel.Opacity == 0 && !headerPanel.IsHitTestVisible);
            var hit = win.InputHitTest(selected.TranslatePoint(new Point(selected.ActualWidth / 2, 1), win)) as DependencyObject;
            while (hit != null) { if (hit is TabItem || hit is System.Windows.Controls.Primitives.TabPanel) hitTestSafe = false; hit = VisualTreeHelper.GetParent(hit); }
            var typography = new List<object>();
            bool typographyPreserved = true;
            void CheckTypography(string name, FrameworkElement element, int weight, string color)
            {
                FontWeight actualWeight = element is TextBlock block ? block.FontWeight : ((Control)element).FontWeight;
                Brush actualColor = element is TextBlock text ? text.Foreground : ((Control)element).Foreground;
                bool preserved = actualWeight.ToOpenTypeWeight() == weight && actualColor.ToString() == color;
                typographyPreserved &= preserved;
                typography.Add(new { name, actualFontWeight = actualWeight.ToOpenTypeWeight(), expectedFontWeight = weight,
                    actualForeground = actualColor.ToString(), expectedForeground = color, preserved,
                    loaded = element.IsLoaded, visible = element.IsVisible, width = element.ActualWidth, height = element.ActualHeight });
            }
            if (tabs.SelectedIndex == 0)
            {
                CheckTypography("FieldLabel", label, expectedWeight, expectedLabelColor);
                CheckTypography("NameBox", editor, expectedWeight, expectedEditorColor);
            }
            else
            {
                CheckTypography("SettingsOuterFieldLabel", settingsLabel, expectedWeight, expectedLabelColor);
                CheckTypography("SettingsNestedFieldLabel", nestedLabel, expectedNestedWeight, expectedLabelColor);
                CheckTypography("SettingsNestedEditor", nestedEditor, expectedNestedWeight, expectedEditorColor);
            }
            Save(Path.Combine(root, "proof.json"), new {
                stage, pid = Environment.ProcessId, hwnd = new WindowInteropHelper(win).Handle.ToInt64(),
                clr = Environment.Version.ToString(), presentationFramework = typeof(Window).Assembly.GetName().Version!.ToString(),
                presentationFileVersion = FileVersionInfo.GetVersionInfo(typeof(Window).Assembly.Location).FileVersion,
                sourceSha256 = Hash(source), appSourceSha256 = Hash(appSource), selectedIndex = tabs.SelectedIndex,
                selectedContentExpected = ReferenceEquals(tabs.SelectedContent, tabs.SelectedIndex == 0 ? content : settings),
                loaded = selected.IsLoaded, visible = selected.IsVisible, width = selected.ActualWidth, height = selected.ActualHeight,
                listSelectionPreserved = list.SelectedIndex == 1, editorPreserved = editor.Text == "Selected synthetic website",
                headerlessLayout = layout, keyboardSafe, hitTestSafe, typographyPreserved, typography,
                nestedSelectionPreserved = nested.SelectedIndex == 0,
                contentX = origin.X, contentY = origin.Y, borderWidth = border.ActualWidth,
                headerHeight = headerPanel?.ActualHeight, headerOpacity = headerPanel?.Opacity,
                headerHitTest = headerPanel?.IsHitTestVisible,
                focusedType = Keyboard.FocusedElement?.GetType().Name,
                headerFocusability = tabs.Items.Cast<TabItem>().Select(item => new { item.Focusable, item.IsTabStop, item.ActualHeight }).ToArray()
            });
            File.WriteAllText(Path.Combine(root, "ack.txt.tmp"), stage);
            File.Move(Path.Combine(root, "ack.txt.tmp"), Path.Combine(root, "ack.txt"), true);
        }
        win.Loaded += (_, _) => {
            tabs.ApplyTemplate(); tabs.SelectedIndex = -1; tabs.SelectedIndex = 0;
            win.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => Proof("ready")));
        };
        var lifetime = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => {
            if (lifetime.Elapsed.TotalSeconds > 90) { timer.Stop(); win.Close(); return; }
            string path = Path.Combine(root, "command.txt");
            if (!File.Exists(path)) return;
            string command = File.ReadAllText(path); File.Delete(path);
            if (command == "exit") { timer.Stop(); win.Close(); return; }
            if (command == "0" || command == "1") tabs.SelectedIndex = int.Parse(command);
            else if (command == "keyboard")
            {
                keyboardSafe &= anchor.Focus() && ReferenceEquals(Keyboard.FocusedElement, anchor);
                for (int i = 0; i < 8; i++)
                {
                    keyboardSafe &= ((UIElement)Keyboard.FocusedElement).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    keyboardSafe &= Keyboard.FocusedElement is not TabItem && tabs.SelectedIndex == 0;
                }
            }
            else throw new InvalidOperationException("UnknownCommand");
            win.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => Proof(command)));
        };
        timer.Start(); app.Run(win);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);
    static string ImagePath(Process process)
    {
        var path = new StringBuilder(32768); int length = path.Capacity;
        Require(QueryFullProcessImageName(process.Handle, 0, path, ref length), "ProcessPathUnavailable");
        return path.ToString();
    }
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    static string Sid(Process process)
    {
        Require(OpenProcessToken(process.Handle, 8, out var token), "ProcessTokenUnavailable");
        try { using var identity = new WindowsIdentity(token); return identity.User!.Value; }
        finally { CloseHandle(token); }
    }
    static int Observe(string source, string appSource, string root)
    {
        Require(!Directory.Exists(root), "ResultDirectoryMustBeNew"); Directory.CreateDirectory(root);
        string exe = Environment.ProcessPath!, assembly = typeof(Program).Assembly.Location;
        string exeHash = Hash(exe), assemblyHash = Hash(assembly), sourceHash = Hash(source), appSourceHash = Hash(appSource);
        using var self = Process.GetCurrentProcess();
        string sid = Sid(self); int session = self.SessionId;
        Process? child = null; long start = 0; bool cleaned = false, forced = false, passed = true;
        string failure = "None";
        var cases = new List<object>();
        void Guard()
        {
            Require(child != null && !child.HasExited && child.StartTime.ToUniversalTime().Ticks == start &&
                child.SessionId == session && string.Equals(ImagePath(child), exe, StringComparison.OrdinalIgnoreCase) &&
                Sid(child) == sid && Hash(exe) == exeHash && Hash(assembly) == assemblyHash && Hash(source) == sourceHash && Hash(appSource) == appSourceHash, "OwnedHostIdentityLost");
        }
        JsonElement Wait(string stage)
        {
            var deadline = Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(root, "ack.txt"))) { Guard(); Require(deadline.Elapsed.TotalSeconds < 15, "HostAckDeadline"); Thread.Sleep(50); }
            Require(File.ReadAllText(Path.Combine(root, "ack.txt")) == stage, "HostAckMismatch");
            return JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "proof.json"))).RootElement.Clone();
        }
        void Measure(string stage, JsonElement proof)
        {
            Guard();
            var hwnd = new IntPtr(proof.GetProperty("hwnd").GetInt64());
            GetWindowThreadProcessId(hwnd, out uint windowPid);
            Require(windowPid == child!.Id && IsWindowVisible(hwnd) && proof.GetProperty("pid").GetInt32() == child.Id &&
                proof.GetProperty("sourceSha256").GetString() == sourceHash && proof.GetProperty("appSourceSha256").GetString() == appSourceHash && proof.GetProperty("clr").GetString()!.StartsWith("8."), "OwnedWindowIdentityLost");
            var window = AutomationElement.FromHandle(hwnd);
            Require(window.Current.ProcessId == child.Id && window.Current.NativeWindowHandle == hwnd.ToInt32() && window.Current.Name == Title, "AutomationWindowMismatch");
            var tab = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "MainTabs"));
            Require(tab.Count == 1 && tab[0].Current.ProcessId == child.Id, "TabNotUnique");
            var selection = ((SelectionPattern)tab[0].GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection();
            Require(selection.Length == 1 && selection[0].Current.ProcessId == child.Id, "SelectedTabNotOwned");
            var pattern = (SelectionItemPattern)selection[0].GetCurrentPattern(SelectionItemPattern.Pattern);
            int selected = proof.GetProperty("selectedIndex").GetInt32();
            int expectedIndex = stage == "B" ? 1 : 0;
            Require(selected == expectedIndex, "StageSelectionMismatch");
            Require(pattern.Current.IsSelected && Automation.Compare(pattern.Current.SelectionContainer, tab[0]) &&
                selection[0].Current.Name == (selected == 0 ? "Websites" : "Settings"), "SelectedTabMismatch");
            string[] ids = selected == 0 ? new[] { "WorkflowList", "NameBox" } : new[] { "SettingsEditor" };
            var counts = new Dictionary<string, object>();
            bool peers = true;
            foreach (string id in ids)
            {
                var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, id);
                var fromRoot = window.FindAll(TreeScope.Descendants, condition);
                var fromSelected = selection[0].FindAll(TreeScope.Descendants, condition);
                bool owned = fromRoot.Count == 1 && fromSelected.Count == 1 && fromRoot[0].Current.ProcessId == child.Id &&
                    Automation.Compare(fromRoot[0], fromSelected[0]) && !fromRoot[0].Current.IsOffscreen && fromRoot[0].Current.IsEnabled;
                peers &= owned;
                counts[id] = new { root = fromRoot.Count, selectedTab = fromSelected.Count, ownedVisibleEnabled = owned };
            }
            bool behavior = proof.GetProperty("loaded").GetBoolean() && proof.GetProperty("visible").GetBoolean() &&
                proof.GetProperty("width").GetDouble() > 0 && proof.GetProperty("height").GetDouble() > 0 &&
                new[] { "selectedContentExpected", "listSelectionPreserved", "editorPreserved", "headerlessLayout", "keyboardSafe", "hitTestSafe", "nestedSelectionPreserved" }.All(p => proof.GetProperty(p).GetBoolean());
            bool typography = proof.GetProperty("typographyPreserved").GetBoolean();
            passed &= peers && behavior && typography;
            cases.Add(new { stage, peersAccessible = peers, behaviorPreserved = behavior, typographyPreserved = typography, counts, proof });
        }
        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = root };
            info.ArgumentList.Add(assembly); info.ArgumentList.Add("--host"); info.ArgumentList.Add(source); info.ArgumentList.Add(appSource); info.ArgumentList.Add(root);
            child = Process.Start(info)!; _ = child.Handle; start = child.StartTime.ToUniversalTime().Ticks;
            Guard(); Measure("A", Wait("ready"));
            foreach (string command in new[] { "1", "0", "keyboard" })
            {
                Guard(); File.Delete(Path.Combine(root, "ack.txt")); File.WriteAllText(Path.Combine(root, "command.txt.tmp"), command);
                File.Move(Path.Combine(root, "command.txt.tmp"), Path.Combine(root, "command.txt"));
                Measure(command == "1" ? "B" : command == "0" ? "A-again" : "keyboard-navigation", Wait(command));
            }
        }
        catch (Exception error) { Save(Path.Combine(root, "observer-error.json"), new { detail = error.ToString() }); passed = false; failure = error.GetType().Name + ":" + (error is InvalidOperationException ? error.Message : "HarnessFailure"); }
        finally
        {
            if (child != null)
            {
                if (!child.HasExited)
                {
                    Guard(); File.WriteAllText(Path.Combine(root, "command.txt.tmp"), "exit");
                    File.Move(Path.Combine(root, "command.txt.tmp"), Path.Combine(root, "command.txt"), true);
                    if (!child.WaitForExit(15000)) { Guard(); child.Kill(); forced = true; child.WaitForExit(5000); }
                }
                cleaned = child.HasExited && child.ExitCode == 0 && !forced;
            }
        }
        passed &= cleaned;
        var result = new { passed, failure, sourceSha256 = sourceHash, appSourceSha256 = appSourceHash, assemblySha256 = assemblyHash, hostExecutableSha256 = exeHash,
            sid, session, pid = child?.Id, startTicks = start.ToString(), cases, cleanupVerified = cleaned, forcedCleanup = forced };
        Save(Path.Combine(root, "result.json"), result); Console.WriteLine(JsonSerializer.Serialize(result, Json));
        child?.Dispose(); return passed ? 0 : 1;
    }
}
