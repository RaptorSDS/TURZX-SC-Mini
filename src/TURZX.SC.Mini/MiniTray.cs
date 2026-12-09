using System.Diagnostics;
using System.Drawing;
using System.IO.Ports;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TURZX.NativeTheme.Runner;
using TURZX.StarCitizen.Bridge;
using TURZX.StarCitizen.Bridge.Telemetry;
using TURZX.WinUsbDisplay.Studio.NativeTheme;

namespace TURZX.StarCitizen.Mini;

/// <summary>
/// Tray icon: reads the game's telemetry, draws the Star Citizen screen once a second and sends it to
/// display 1 and display 2. Each display has its own COM port, protocol, backlight and 180° turn.
/// </summary>
internal sealed class MiniTray : ApplicationContext
{
    private const string Title = "TURZX SC Mini";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "TURZX SC Mini";

    private readonly MiniSettings settings;
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();
    private readonly SynchronizationContext ui;
    private readonly CancellationTokenSource stop = new();
    private readonly LiveState live = new();
    private readonly DisplayOutput[] outputs;
    private readonly Lock previewGate = new();
    private Bitmap? latest;
    private string gameState = "offline";
    private Form? preview;
    private IReadOnlyList<(string Port, string Label)> usbDisplays = [];

    internal MiniTray(MiniSettings settings)
    {
        this.settings = settings;
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        icon = new NotifyIcon
        {
            Icon = TrayIcon(),
            Text = Title,
            ContextMenuStrip = menu,
            Visible = true
        };
        menu.Opening += (_, _) => BuildMenu();
        // Left click opens the same menu as the right click.
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowMenu(); };

        outputs = settings.Displays.Take(2).Select((slot, i) => new DisplayOutput($"Display {i + 1}", slot)).ToArray();
        foreach (DisplayOutput output in outputs)
        {
            DisplayOutput o = output;
            string lastError = "";
            o.StatusChanged += () => ui.Post(_ =>
            {
                UpdateTooltip();
                // One balloon per new error, not one every retry.
                if (o.Status.StartsWith("Fehler", StringComparison.Ordinal) && o.Status != lastError)
                    icon.ShowBalloonTip(5000, Title, o.ToString(), ToolTipIcon.Warning);
                lastError = o.Status.StartsWith("Fehler", StringComparison.Ordinal) ? o.Status : "";
            }, null);
        }

        string shipsFolder = ShipsFolder.Path_;
        _ = TelemetryReader.RunAsync(settings.Target, settings.GameLog, live, stop.Token);
        _ = Task.Run(() => RenderLoop(shipsFolder, stop.Token));
        UpdateTooltip();
    }

    /// <summary>The SC Mini symbol (sc-mini.ico in the exe) in the tray size of this screen.</summary>
    private static Icon TrayIcon()
    {
        using Stream? stream = typeof(MiniTray).Assembly.GetManifestResourceStream("sc-mini.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream, SystemInformation.SmallIconSize);
    }

    /// <summary>NotifyIcon opens its menu only on right click; its own (non-public) method does it for the left click too.</summary>
    private void ShowMenu() =>
        typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.Invoke(icon, null);

    /// <summary>Once a second: telemetry → values → screen → both displays (they only send changed tiles).</summary>
    private async Task RenderLoop(string shipsFolder, CancellationToken token)
    {
        using var dashboard = new Dashboard(shipsFolder);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var starField = new StarField();
        do
        {
            try
            {
                (TelemetryStreamResponse? frame, string state, string? lastEvent) = live.Snapshot();
                Dictionary<string, object> values = TelemetryValues.From(frame, state, lastEvent);
                // Draw each orientation only when a display uses it (the preview follows display 1).
                bool[] landscape = outputs.Select(o => o.Landscape).ToArray();
                Bitmap? tall = landscape.Any(l => !l) ? dashboard.Render(values, landscape: false) : null;
                Bitmap? wide = landscape.Any(l => l) ? dashboard.Render(values, landscape: true) : null;
                // Screen saver: 15 min offline or in the menu -> slowly drifting stars round the ring.
                DateTime now = DateTime.UtcNow;
                if (starField.Tick(state, now) && settings.Stars)
                {
                    if (tall is not null) starField.Draw(tall, now);
                    if (wide is not null) starField.Draw(wide, now);
                }
                for (int i = 0; i < outputs.Length; i++)
                    outputs[i].Show(landscape[i] ? wide! : tall!);
                Bitmap screen = landscape[0] ? wide! : tall!;
                (landscape[0] ? tall : wide)?.Dispose();
                lock (previewGate)
                {
                    latest?.Dispose();
                    latest = screen;
                }
                string summary = state == "ship" && values.TryGetValue("ship", out object? ship) && ship is string s && s.Length > 0
                    ? $"im Schiff ({s})"
                    : state switch { "foot" => "zu Fuß", "menu" => "Menü / warte auf Spawn", "ship" => "im Schiff", _ => "offline" };
                if (summary != gameState)
                {
                    gameState = summary;
                    ui.Post(_ => UpdateTooltip(), null);
                }
                ui.Post(_ => preview?.Invalidate(), null);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ExternalException)
            {
                // A bad value or GDI hiccup: skip this second.
            }
        }
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false) is true);
    }

    private void UpdateTooltip()
    {
        string text = $"{Title}\nSC: {gameState}\n" + string.Join("\n", outputs.Select(o => o.ToString()));
        icon.Text = text.Length > 127 ? text[..127] : text;
    }

    private void BuildMenu()
    {
        menu.Items.Clear();
        menu.Items.Add(new ToolStripMenuItem($"Star Citizen: {gameState}") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());

        string[] ports = SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
        usbDisplays = WinUsbScaledSession.List();
        for (int i = 0; i < outputs.Length; i++)
            menu.Items.Add(DisplayMenu(i, ports));

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Vorschau", null, (_, _) => ShowPreview());
        menu.Items.Add("Telemetrie in Star Citizen einschalten…", null, (_, _) => EnableTelemetry());
        menu.Items.Add("Schiffsbilder-Ordner öffnen", null, (_, _) => OpenFolder(ShipsFolder.Path_));
        menu.Items.Add(new ToolStripMenuItem("Sterne nach 15 min offline", null, (_, _) =>
        {
            settings.Stars = !settings.Stars;
            settings.Save();
        }) { Checked = settings.Stars });
        menu.Items.Add(new ToolStripMenuItem("Mit Windows starten", null, (_, _) => ToggleAutostart()) { Checked = AutostartOn });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => ExitThread());
    }

    private ToolStripMenuItem DisplayMenu(int index, string[] ports)
    {
        DisplaySlot slot = settings.Displays[index];
        DisplayOutput output = outputs[index];
        var root = new ToolStripMenuItem(slot.Port.Length == 0 ? $"Display {index + 1}: aus" : $"Display {index + 1}: {output.Status}");

        var portMenu = new ToolStripMenuItem("Anschluss");
        portMenu.DropDownItems.Add(new ToolStripMenuItem("Aus", null, (_, _) => Change(index, s => s.Port = ""))
            { Checked = slot.Port.Length == 0 });
        foreach (string port in ports)
        {
            string p = port;
            string label = PortIdentity.Detect(p) is { } kind ? $"{p} ({PortIdentity.Name(kind)})" : p;
            int usedBy = Array.FindIndex(settings.Displays.Take(2).ToArray(), d => d.Port.Equals(p, StringComparison.OrdinalIgnoreCase));
            if (usedBy >= 0 && usedBy != index)
                label += $" – Display {usedBy + 1}";
            portMenu.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) => Change(index, s => s.Port = p))
            {
                Checked = slot.Port.Equals(p, StringComparison.OrdinalIgnoreCase),
                Enabled = usedBy < 0 || usedBy == index
            });
        }
        // Larger Turzx displays (4.6", 5.2", …) on USB: the 3.5" screen is scaled up.
        var usb = usbDisplays;
        if (usb.Count > 0)
            portMenu.DropDownItems.Add(new ToolStripSeparator());
        foreach ((string port, string text) in usb)
        {
            string p = port;
            int usedBy = Array.FindIndex(settings.Displays.Take(2).ToArray(), d => d.Port.Equals(p, StringComparison.OrdinalIgnoreCase));
            portMenu.DropDownItems.Add(new ToolStripMenuItem(text + " – skaliert" + (usedBy >= 0 && usedBy != index ? $" – Display {usedBy + 1}" : ""),
                null, (_, _) => Change(index, s => s.Port = p))
            {
                Checked = slot.Port.Equals(p, StringComparison.OrdinalIgnoreCase),
                Enabled = usedBy < 0 || usedBy == index
            });
        }
        if (WinUsbScaledSession.IsUsbPort(slot.Port) && !usb.Any(d => d.Port.Equals(slot.Port, StringComparison.OrdinalIgnoreCase)))
            portMenu.DropDownItems.Add(new ToolStripMenuItem(WinUsbScaledSession.Label(slot.Port) + " (nicht gefunden)") { Checked = true, Enabled = false });
        if (ports.Length == 0 && usb.Count == 0)
            portMenu.DropDownItems.Add(new ToolStripMenuItem("(kein Display gefunden)") { Enabled = false });
        root.DropDownItems.Add(portMenu);

        var protocol = new ToolStripMenuItem("Protokoll");
        foreach ((string value, string text) in new[] { ("auto", "Automatisch"), ("turzx", "Turzx"), ("xuanfang", "XuanFang (Rev. B)") })
            protocol.DropDownItems.Add(new ToolStripMenuItem(text, null, (_, _) => Change(index, s => s.Protocol = value))
                { Checked = slot.Protocol.Equals(value, StringComparison.OrdinalIgnoreCase) });
        root.DropDownItems.Add(protocol);

        var brightness = new ToolStripMenuItem("Helligkeit");
        foreach (int level in new[] { 0, 10, 25, 50, 75, 100 })
            brightness.DropDownItems.Add(new ToolStripMenuItem(level == 0 ? "dunkel (0 %)" : $"{level} %", null, (_, _) =>
            {
                slot.Brightness = level;
                settings.Save();
                output.SetBrightness(level);
            })
            { Checked = slot.Brightness == level });
        root.DropDownItems.Add(brightness);

        var layout = new ToolStripMenuItem("Ausrichtung");
        layout.DropDownItems.Add(new ToolStripMenuItem("Hochkant (Schiff oben, Pilot unten)", null, (_, _) => Change(index, s => s.Landscape = false))
            { Checked = !slot.Landscape });
        layout.DropDownItems.Add(new ToolStripMenuItem("Quer 90° (Schiff links, Pilot rechts)", null, (_, _) => Change(index, s => s.Landscape = true))
            { Checked = slot.Landscape });
        root.DropDownItems.Add(layout);
        root.DropDownItems.Add(new ToolStripMenuItem("Um 180° drehen", null, (_, _) => Change(index, s => s.Invert = !s.Invert))
            { Checked = slot.Invert });
        root.DropDownItems.Add("Neu senden", null, (_, _) => Change(index, _ => { }));
        return root;
    }

    private void Change(int index, Action<DisplaySlot> edit)
    {
        DisplaySlot slot = settings.Displays[index];
        edit(slot);
        settings.Save();
        outputs[index].Apply(slot);
        UpdateTooltip();
    }

    private void ShowPreview()
    {
        if (preview is { IsDisposed: false })
        {
            preview.Activate();
            return;
        }
        var form = new PreviewForm(() =>
        {
            lock (previewGate)
                return latest is null ? null : new Bitmap(latest);
        });
        form.FormClosed += (_, _) => preview = null;
        preview = form;
        form.Show();
    }

    private void EnableTelemetry()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Star-Citizen-Ordner wählen (z. B. …\\StarCitizen\\LIVE)",
            UseDescriptionForTitle = true,
            InitialDirectory = new[] { @"C:\Program Files\Roberts Space Industries\StarCitizen\LIVE", @"D:\Roberts Space Industries\StarCitizen\LIVE" }
                .FirstOrDefault(Directory.Exists) ?? ""
        };
        if (dialog.ShowDialog() != DialogResult.OK)
            return;
        try
        {
            if (Setup.Enable(dialog.SelectedPath) != 0)
            {
                MessageBox.Show($"Ordner nicht gefunden: {dialog.SelectedPath}", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            MessageBox.Show(
                "Telemetrie eingeschaltet (Benutzervariable GRPC_CLIENT_SERVER_ENABLED und user.cfg).\n\n" +
                "Jetzt den RSI Launcher ganz beenden (auch das Tray-Symbol), neu starten und das Spiel starten. " +
                "Werte kommen erst, wenn die Figur gespawnt ist.",
                Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageBox.Show($"Fehler: {error.Message}\n\nEvtl. als Administrator starten (user.cfg unter Programme).",
                Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private static bool AutostartOn
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
    }

    private static void ToggleAutostart()
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (key.GetValue(RunValue) is string)
            key.DeleteValue(RunValue, false);
        else
            key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
    }

    protected override void ExitThreadCore()
    {
        stop.Cancel();
        icon.Visible = false;
        preview?.Close();
        foreach (DisplayOutput output in outputs)
            output.Dispose();
        lock (previewGate)
            latest?.Dispose();
        icon.Dispose();
        menu.Dispose();
        base.ExitThreadCore();
    }
}

/// <summary>Shows the current screen at its real size, as the displays get it.</summary>
internal sealed class PreviewForm : Form
{
    private readonly Func<Bitmap?> latest;

    internal PreviewForm(Func<Bitmap?> latest)
    {
        this.latest = latest;
        Text = "TURZX SC Mini – Vorschau";
        ClientSize = new Size(Dashboard.Width, Dashboard.Height);
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        BackColor = Color.Black;
        AutoScaleMode = AutoScaleMode.None;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using Bitmap? frame = latest();
        if (frame is null)
            return;
        if (ClientSize != frame.Size)
            ClientSize = frame.Size;   // display 1 switched orientation
        e.Graphics.DrawImage(frame, new Rectangle(0, 0, frame.Width, frame.Height));
    }
}
