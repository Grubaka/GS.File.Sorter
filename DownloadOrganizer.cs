// GS.Download.Sorter — оконная оболочка над Organizer.ps1.
// Сборка: build.cmd (компилятор есть в любой Windows 10/11, ставить ничего не нужно).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("GS.Download.Sorter")]
[assembly: System.Reflection.AssemblyProduct("GS.Download.Sorter")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.1")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.1")]
[assembly: System.Reflection.AssemblyInformationalVersion(Updater.Version)]

static class Paths
{
    public static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    // Скрипт сортировки встроен в exe и при запуске кладётся в служебную папку профиля
    public static string Script { get { return Path.Combine(Data, "engine", "Organizer.ps1"); } }

    // Достаёт встроенный скрипт; если файл отсутствует или изменён — перезаписывает его
    public static void EnsureScript()
    {
        byte[] want;
        using (var s = typeof(Paths).Assembly.GetManifestResourceStream("Organizer.ps1"))
        using (var ms = new MemoryStream()) { s.CopyTo(ms); want = ms.ToArray(); }
        Directory.CreateDirectory(Path.GetDirectoryName(Script));
        if (File.Exists(Script))
        {
            var have = File.ReadAllBytes(Script);
            if (have.Length == want.Length && System.Linq.Enumerable.SequenceEqual(have, want)) return;
        }
        File.WriteAllBytes(Script, want);
    }
    // GSDS_DATA / GSDS_DOWNLOADS — для демо и тестов: работать на отдельных папках, не трогая настоящие
    static readonly string DemoData = Environment.GetEnvironmentVariable("GSDS_DATA");
    public static bool Demo { get { return !string.IsNullOrEmpty(DemoData); } }
    public static readonly string Data = Demo ? DemoData : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DownloadOrganizer");
    public static string Tag { get { return Path.GetFileName(Data.TrimEnd('\\')); } }
    public static readonly string ModeFile = Path.Combine(Data, "mode.txt");
    public static readonly string Report = Path.Combine(Data, "preview.html");
    public static readonly string SinceFile = Path.Combine(Data, "since.txt");
    public static readonly string Log = Path.Combine(Data, "moves.jsonl");
    public static readonly string AllFilesFlag = Path.Combine(Data, "all-files.flag");
    public static readonly string StartupLink = Demo ? Path.Combine(Data, "startup.lnk") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Download Organizer.lnk");
    public static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
    public static string WatchMutex { get { return @"Local\DownloadOrganizerWatch-" + Tag; } }

    public static string Downloads()
    {
        var demo = Environment.GetEnvironmentVariable("GSDS_DOWNLOADS");
        if (!string.IsNullOrEmpty(demo)) return demo;
        try
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
            {
                var v = k == null ? null : k.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string;
                if (!string.IsNullOrEmpty(v)) return Environment.ExpandEnvironmentVariables(v);
            }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}

static class Engine
{
    static string Quote(string s) { return "'" + s.Replace("'", "''") + "'"; }

    // Запускает Organizer.ps1 в выбранном режиме и возвращает строки результата.
    public static List<string[]> Run(string mode, out string error)
    {
        error = null;
        var cmd = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; & " + Quote(Paths.Script) + " -Mode " + mode + " -NoOpen" +
            " -Root " + Quote(Paths.Downloads()) + " -Data " + Quote(Paths.Data);
        var psi = new ProcessStartInfo(Paths.PowerShell,
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + cmd.Replace("\"", "\\\"") + "\"");
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.GetEncoding(866);
        psi.WorkingDirectory = Paths.AppDir;
        var rows = new List<string[]>();
        using (var p = Process.Start(psi))
        {
            var errTask = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            var err = errTask.Result;
            var json = output.Trim();
            int start = json.IndexOf('[');
            if (start < 0)
            {
                error = string.IsNullOrWhiteSpace(err) ? "Скрипт ничего не вернул." : err.Trim();
                return rows;
            }
            var parsed = new JavaScriptSerializer().DeserializeObject(json.Substring(start)) as object[];
            if (parsed != null)
                foreach (var o in parsed)
                {
                    var d = o as IDictionary;
                    if (d == null) continue;
                    rows.Add(new[] { Convert.ToString(d["source"]), Convert.ToString(d["dest"]), Convert.ToString(d["status"]) });
                }
        }
        return rows;
    }

    // Журнал переносов: что, куда и когда перенесено (в т.ч. фоновой сортировкой). Новые сверху.
    public static List<string[]> ReadJournal(int max)
    {
        var rows = new List<string[]>();
        if (!File.Exists(Paths.Log)) return rows;
        string[] lines;
        using (var fs = new FileStream(Paths.Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var sr = new StreamReader(fs, Encoding.UTF8))
            lines = sr.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var js = new JavaScriptSerializer();
        var last = new Dictionary<string, IDictionary>();
        var order = new List<string>();
        foreach (var line in lines)
        {
            IDictionary d;
            try { d = js.DeserializeObject(line) as IDictionary; } catch { continue; }
            if (d == null || !d.Contains("id")) continue;
            var id = Convert.ToString(d["id"]);
            if (!last.ContainsKey(id)) order.Add(id);
            last[id] = d;
        }
        string root = Paths.Downloads().TrimEnd('\\') + "\\";
        for (int k = order.Count - 1; k >= 0 && rows.Count < max; k--)
        {
            var d = last[order[k]];
            var phase = Convert.ToString(d["phase"]);
            if (phase != "moved" && phase != "undone") continue;
            var from = Convert.ToString(d["from"]); var to = Convert.ToString(d["to"]);
            DateTime when;
            string ts = DateTime.TryParse(Convert.ToString(d["t"]), null, System.Globalization.DateTimeStyles.RoundtripKind, out when)
                ? when.ToLocalTime().ToString("dd.MM HH:mm") : "";
            string rel = to.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? to.Substring(root.Length) : to;
            rows.Add(phase == "moved"
                ? new[] { Path.GetFileName(from), rel, "Перенесён · " + ts }
                : new[] { Path.GetFileName(from), "возвращён в Загрузки", "Возвращён · " + ts });
        }
        return rows;
    }

    public static bool WatcherRunning()
    {
        Mutex m;
        if (Mutex.TryOpenExisting(Paths.WatchMutex, out m)) { m.Dispose(); return true; }
        return false;
    }

    public static void StartWatcher()
    {
        if (WatcherRunning()) return;
        var psi = new ProcessStartInfo(Paths.PowerShell,
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + Paths.Script + "\" -Mode Watch" +
            " -Root \"" + Paths.Downloads().TrimEnd('\\') + "\" -Data \"" + Paths.Data.TrimEnd('\\') + "\"");
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WorkingDirectory = Paths.AppDir;
        Process.Start(psi);
    }

    public static void StopWatcher()
    {
        using (var s = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='powershell.exe'"))
            foreach (ManagementObject mo in s.Get())
            {
                var cl = Convert.ToString(mo["CommandLine"]);
                // Только «свой» фоновый процесс: с нашей папкой данных (или старый, запущенный без -Data)
                bool ours = cl.IndexOf("\"" + Paths.Data.TrimEnd('\\') + "\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (!Paths.Demo && cl.IndexOf("-Data", StringComparison.OrdinalIgnoreCase) < 0);
                if (ours && cl.IndexOf("Organizer.ps1", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    cl.IndexOf("-Mode Watch", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    try { Process.GetProcessById(Convert.ToInt32(mo["ProcessId"])).Kill(); } catch { }
                }
            }
    }

    public static bool AutoOn()
    {
        try { return File.Exists(Paths.ModeFile) && File.ReadAllText(Paths.ModeFile).Trim() == "Auto"; }
        catch { return false; }
    }

    public static bool OnlyNew() { return !File.Exists(Paths.AllFilesFlag); }

    // Только новые: запомнить момент, раньше которого фоновая сортировка файлы не трогает.
    public static void SetOnlyNew(bool onlyNew, bool autoOn)
    {
        Directory.CreateDirectory(Paths.Data);
        if (onlyNew) { if (File.Exists(Paths.AllFilesFlag)) File.Delete(Paths.AllFilesFlag); }
        else File.WriteAllText(Paths.AllFilesFlag, "1");
        if (onlyNew && autoOn) { if (!File.Exists(Paths.SinceFile)) File.WriteAllText(Paths.SinceFile, DateTime.UtcNow.ToString("o")); }
        else if (File.Exists(Paths.SinceFile)) File.Delete(Paths.SinceFile);
    }

    public static void SetAuto(bool on)
    {
        Directory.CreateDirectory(Paths.Data);
        if (File.Exists(Paths.SinceFile)) File.Delete(Paths.SinceFile);
        SetOnlyNew(OnlyNew(), on);
        File.WriteAllText(Paths.ModeFile, on ? "Auto" : "Preview");
        if (on)
        {
            CreateStartupLink();
            StartWatcher();
        }
        else
        {
            if (File.Exists(Paths.StartupLink)) File.Delete(Paths.StartupLink);
            StopWatcher();
        }
    }

    static void CreateStartupLink()
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(shellType);
        dynamic lnk = shell.CreateShortcut(Paths.StartupLink);
        lnk.TargetPath = Application.ExecutablePath;
        lnk.Arguments = "--watch";
        lnk.WorkingDirectory = Paths.AppDir;
        lnk.Description = "Фоновая сортировка папки Загрузки";
        lnk.Save();
    }
}

class MainForm : Form
{
    public const string AppName = "GS.Download.Sorter";
    public const string Tagline = "Автоматический сортировщик загружаемых файлов в папке Загрузка";

    readonly ToggleSwitch tglAuto = new ToggleSwitch("Автосортировка в фоне (работает и после перезагрузки)");
    readonly ToggleSwitch tglNew = new ToggleSwitch("Только новые загрузки — то, что уже лежит в Загрузках, не трогать");
    readonly Label lblState = new Label();
    readonly DarkList list = new DarkList();
    readonly Label lblStatus = new Label();
    readonly List<FlatButton> actionButtons = new List<FlatButton>();
    FlatButton btnUpdate;

    public void SetUpdateButton(string text, bool enabled)
    {
        btnUpdate.Text = text; btnUpdate.Enabled = enabled; btnUpdate.Invalidate();
    }
    bool loading;

    static Bitmap Res(string name)
    {
        using (var s = typeof(MainForm).Assembly.GetManifestResourceStream(name))
            return new Bitmap(s);
    }

    public MainForm()
    {
        Text = AppName + " — " + Tagline;
        Font = new Font("Segoe UI", 10f);
        ClientSize = new Size(1260, 760);
        MinimumSize = new Size(1180, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        var griffin = new LiquidGriffin(Res("grifon.png")) { Dock = DockStyle.Left, Width = 420 };

        var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };

        var logo = new ImageBox(Res("logo.png")) { Location = new Point(36, 30), Size = new Size(72, 72) };
        var title = new Label { Text = AppName, AutoSize = true, Location = new Point(118, 30), Font = new Font("Segoe UI Semibold", 24f), ForeColor = Theme.Text };
        var sub = new Label { Text = Tagline, AutoSize = true, Location = new Point(122, 76), Font = new Font("Segoe UI", 11f), ForeColor = Theme.Accent2 };
        var folder = new Label { AutoSize = true, Location = new Point(38, 120), ForeColor = Theme.Muted, Text = "Папка:  " + Paths.Downloads() };

        var bar = new FlowLayoutPanel { Location = new Point(34, 152), Size = new Size(700, 48), WrapContents = false, BackColor = Theme.Bg, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        bar.Controls.Add(MakeButton("Разобрать сейчас", true, true, "Разложить файлы из Загрузок по папкам.", delegate { ApplyNow(); }));
        bar.Controls.Add(MakeButton("Вернуть всё назад", false, true, "Вернуть перенесённые файлы на старые места.", delegate { UndoAll(); }));
        bar.Controls.Add(MakeButton("Открыть Загрузки", false, false, null, delegate { Process.Start("explorer.exe", "\"" + Paths.Downloads() + "\""); }));
        bar.Controls.Add(MakeButton("Журнал", false, false, "Что, куда и когда было перенесено — в том числе автосортировкой.", delegate { ShowJournal(); }));

        // Окно не уже, чем нужно, чтобы все кнопки поместились в ряд
        int barW = 0;
        foreach (Control c in bar.Controls) barW += c.Width + c.Margin.Horizontal;
        int need = griffin.Width + 36 + barW + 40;
        if (ClientSize.Width < need) ClientSize = new Size(need, ClientSize.Height);
        MinimumSize = new Size(Width - ClientSize.Width + need, 640);

        var card = new Card { Location = new Point(36, 214), Size = new Size(700, 118), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        tglAuto.Location = new Point(18, 14); tglAuto.BackColor = Theme.Card;
        tglNew.Location = new Point(18, 48); tglNew.BackColor = Theme.Card;
        lblState.AutoSize = true; lblState.Location = new Point(20, 84); lblState.ForeColor = Theme.Muted; lblState.BackColor = Theme.Card;
        tglAuto.CheckedChanged += delegate { ToggleAuto(); };
        tglNew.CheckedChanged += delegate { ToggleNew(); };
        card.Controls.AddRange(new Control[] { tglAuto, tglNew, lblState });

        var listFrame = new Card { Location = new Point(36, 348), Size = new Size(700, 330), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, Padding = new Padding(1, 1, 1, 10) };
        list.Dock = DockStyle.Fill;
        list.Columns.Add("Файл", 260); list.Columns.Add("Куда", 300); list.Columns.Add("Статус", 140);
        listFrame.Controls.Add(list);
        listFrame.Resize += delegate { FitColumns(); };

        lblStatus.AutoSize = false; lblStatus.Location = new Point(38, 690); lblStatus.Size = new Size(700, 26);
        lblStatus.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        lblStatus.ForeColor = Theme.Muted;
        lblStatus.Text = "";

        // Версия и проверка обновлений — справа, на строке с папкой
        btnUpdate = new FlatButton("Проверить обновления", false) { Font = new Font("Segoe UI", 9f) };
        btnUpdate.Size = new Size(TextRenderer.MeasureText(btnUpdate.Text, btnUpdate.Font).Width + 26, 30);
        btnUpdate.Click += delegate { if (TrayApp.Instance != null) TrayApp.Instance.CheckUpdates(true); };
        new ToolTip().SetToolTip(btnUpdate, "Проверить на GitHub, нет ли новой версии");
        var ver = new Label { Text = "Версия " + Updater.Version, AutoSize = true, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9.5f) };

        content.Controls.AddRange(new Control[] { logo, title, sub, folder, ver, btnUpdate, bar, card, listFrame, lblStatus });
        content.Resize += delegate
        {
            int w = content.ClientSize.Width - 36 - 36;
            btnUpdate.Location = new Point(content.ClientSize.Width - 36 - btnUpdate.Width, 113);
            ver.Location = new Point(btnUpdate.Left - ver.Width - 10, 119);
            bar.Width = w + 4; card.Width = w; listFrame.Width = w; lblStatus.Width = w;
            listFrame.Height = content.ClientSize.Height - listFrame.Top - 50;
            lblStatus.Top = content.ClientSize.Height - 38;
        };

        Controls.Add(content);
        Controls.Add(griffin);
        HandleCreated += delegate { Theme.DarkTitleBar(this); };
        Shown += delegate { ShowJournal(); };
        RefreshState();

    }

    void FitColumns()
    {
        int w = list.ClientSize.Width;
        if (w < 200) return;
        list.Columns[0].Width = (int)(w * 0.34);
        list.Columns[2].Width = 200;
        list.Columns[1].Width = w - list.Columns[0].Width - 200;
    }

    FlatButton MakeButton(string text, bool primary, bool action, string tip, EventHandler click)
    {
        var b = new FlatButton(text, primary) { Margin = new Padding(0, 0, 10, 0) };
        b.Click += click;
        if (tip != null) new ToolTip().SetToolTip(b, tip);
        if (action) actionButtons.Add(b);
        return b;
    }

    public void RefreshState()
    {
        loading = true;
        bool auto = Engine.AutoOn();
        bool running = Engine.WatcherRunning();
        tglAuto.SetSilently(auto);
        tglNew.SetSilently(Engine.OnlyNew());
        if (auto && running) { lblState.Text = "●  Включено: файл раскладывается через 15–20 секунд после окончания загрузки."; lblState.ForeColor = Theme.Green; }
        else if (auto) { lblState.Text = "●  Включено, но фоновый процесс не запущен. Выключите и включите переключатель снова."; lblState.ForeColor = Theme.Accent2; }
        else { lblState.Text = "○  Выключено: файлы переносятся только по кнопке «Разобрать сейчас»."; lblState.ForeColor = Theme.Muted; }
        loading = false;
    }

    void ToggleAuto()
    {
        if (loading) return;
        if (tglAuto.Checked)
        {
            var what = tglNew.Checked
                ? "В фоне будут раскладываться только НОВЫЕ загрузки. То, что уже лежит в Загрузках, останется на месте."
                : "В фоне будут раскладываться ВСЕ файлы в корне папки Загрузки — и новые, и те, что уже лежат там.";
            var r = MessageBox.Show(what + "\n\nНедокачанные файлы и торренты программа не трогает.\n" +
                "Отменить переносы можно кнопкой «Вернуть всё назад».\n\nВключить?", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) { RefreshState(); return; }
        }
        try { Engine.SetAuto(tglAuto.Checked); }
        catch (Exception ex) { MessageBox.Show(ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        Thread.Sleep(800);
        RefreshState();
        if (TrayApp.Instance != null) TrayApp.Instance.UpdateState();
    }

    void ToggleNew()
    {
        if (loading) return;
        try { Engine.SetOnlyNew(tglNew.Checked, Engine.AutoOn()); }
        catch (Exception ex) { MessageBox.Show(ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    // Сначала показываем план в таблице, потом спрашиваем и только тогда переносим
    void ApplyNow() { RunMode("Preview"); }

    void UndoAll()
    {
        var r = MessageBox.Show("Вернуть все перенесённые файлы обратно в корень папки Загрузки?\nАвтосортировка при этом выключится.",
            AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        try { Engine.SetAuto(false); } catch { }
        RunMode("Undo");
    }

    void RunMode(string mode)
    {
        foreach (var b in actionButtons) b.Enabled = false;
        lblStatus.ForeColor = Theme.Accent2;
        lblStatus.Text = mode == "Preview" ? "Смотрю, что лежит в Загрузках…" : mode == "Apply" ? "Раскладываю файлы…" : "Возвращаю файлы…";
        Task.Run((Action)delegate
        {
            string err;
            List<string[]> rows = null;
            try { rows = Engine.Run(mode, out err); }
            catch (Exception ex) { err = ex.Message; }
            BeginInvoke((Action)delegate { ShowResult(mode, rows, err); });
        });
    }

    void ShowResult(string mode, List<string[]> rows, string err)
    {
        foreach (var b in actionButtons) b.Enabled = true;
        lblStatus.ForeColor = Theme.Muted;
        RefreshState();
        if (err != null)
        {
            lblStatus.Text = "Ошибка.";
            MessageBox.Show(err, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        list.BeginUpdate();
        list.Items.Clear();
        list.Columns[2].Text = "Статус";
        int moved = 0;
        foreach (var r in rows)
        {
            list.Items.Add(new ListViewItem(r));
            if (!(r[2].StartsWith("Пропуск") || r[2].StartsWith("Не перенесён"))) moved++;
        }
        list.EndUpdate();
        FitColumns();
        if (mode == "Preview")
        {
            if (moved == 0) { lblStatus.Text = "В Загрузках нечего раскладывать — всё уже по папкам."; return; }
            lblStatus.ForeColor = Theme.Accent2;
            lblStatus.Text = "План: будет перенесено файлов — " + moved + ". Что куда переедет — в таблице.";
            var q = MessageBox.Show("Перенести файлов: " + moved + "?\n\nЧто куда переедет — в таблице в окне программы.\n" +
                "Отменить потом можно кнопкой «Вернуть всё назад».",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (q == DialogResult.Yes) RunMode("Apply");
            else { lblStatus.ForeColor = Theme.Muted; lblStatus.Text = "Отменено: ничего не перенесено."; }
        }
        else if (mode == "Apply")
            lblStatus.Text = rows.Count == 0 ? "Нечего раскладывать." : "Готово: перенесено " + moved + " из " + rows.Count + ".";
        else
            lblStatus.Text = rows.Count == 0 ? "Возвращать нечего." : "Возвращено: " + moved + ".";
    }

    public void ShowJournal()
    {
        List<string[]> rows;
        try { rows = Engine.ReadJournal(500); }
        catch (Exception ex) { lblStatus.Text = "Не удалось прочитать журнал: " + ex.Message; return; }
        list.BeginUpdate();
        list.Items.Clear();
        list.Columns[2].Text = "Когда";
        foreach (var r in rows) list.Items.Add(new ListViewItem(r));
        list.EndUpdate();
        FitColumns();
        lblStatus.ForeColor = Theme.Muted;
        lblStatus.Text = rows.Count == 0
            ? "Журнал пуст: программа ещё ничего не переносила."
            : "Журнал: последние переносы, новые сверху (" + rows.Count + ").";
    }

    void Info(string s) { MessageBox.Show(s, AppName, MessageBoxButtons.OK, MessageBoxIcon.Information); }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // --watch: запуск из автозагрузки — только иконка в трее, без окна.
        bool watch = args.Length > 0 && args[0] == "--watch";
        bool updated = args.Length > 0 && args[0] == "--updated";   // запуск сразу после обновления
        bool first;
        var single = new Mutex(true, @"Local\GSDownloadSorter-UI-" + Paths.Tag, out first);
        if (!first && updated)
        {
            // Старая версия ещё закрывается — подождём её
            try { first = single.WaitOne(15000); } catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            // Программа уже запущена — просим её показать окно
            if (!watch) { try { EventWaitHandle.OpenExisting(TrayApp.ShowEventName).Set(); } catch { } }
            return;
        }
        if (watch && !Engine.AutoOn()) return;
        try { Paths.EnsureScript(); }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось подготовить файлы программы:\n" + ex.Message, MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayApp(!watch, updated));
        GC.KeepAlive(single);
    }
}
