// Иконка в трее: показывает, что автосортировка работает, и даёт её выключить.
// Программа живёт одной копией: повторный запуск просто открывает окно.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;

class TrayApp : ApplicationContext
{
    public static TrayApp Instance;
    public static string ShowEventName { get { return @"Local\GSDownloadSorter-Show-" + Paths.Tag; } }

    readonly NotifyIcon tray = new NotifyIcon();
    readonly ToolStripMenuItem itemAuto, itemOpen;
    readonly Icon onIcon, offIcon;
    readonly System.Windows.Forms.Timer watchdog = new System.Windows.Forms.Timer();
    readonly Control invoker = new Control();
    global::MainForm form;
    bool balloonShown, exiting, checking;
    Updater.Release pendingUpdate;   // найденная новая версия, о которой сообщили в уведомлении
    readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer();

    public TrayApp(bool showWindow, bool justUpdated)
    {
        Instance = this;
        var h = invoker.Handle; // окно-посредник для вызовов из других потоков

        using (var s = typeof(TrayApp).Assembly.GetManifestResourceStream("app.ico"))
            onIcon = new Icon(s, SystemInformation.SmallIconSize);
        offIcon = Gray(onIcon);

        var menu = new ContextMenuStrip();
        itemOpen = new ToolStripMenuItem("Открыть " + global::MainForm.AppName, null, delegate { ShowWindow(false); });
        itemOpen.Font = new Font(itemOpen.Font, FontStyle.Bold);
        itemAuto = new ToolStripMenuItem("Автосортировка", null, delegate { ToggleFromTray(); });
        menu.Items.Add(itemOpen);
        menu.Items.Add(new ToolStripMenuItem("Журнал переносов", null, delegate { ShowWindow(true); }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(itemAuto);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Проверить обновления (версия " + Updater.Version + ")", null, delegate { CheckUpdates(true); }));
        menu.Items.Add(new ToolStripMenuItem("Выход", null, delegate { Exit(); }));

        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { ShowWindow(false); };
        tray.BalloonTipClicked += delegate
        {
            ShowWindow(false);
            if (pendingUpdate != null) { var r = pendingUpdate; pendingUpdate = null; PromptUpdate(r); }
        };
        UpdateState();
        tray.Visible = true;

        // Перезапускаем фоновый процесс, чтобы он работал на текущей версии скрипта
        if (Engine.AutoOn()) { try { Engine.StopWatcher(); Engine.StartWatcher(); } catch { } try { Engine.CreateStartupLink(); } catch { } }

        // Если фоновый процесс упал — поднимаем его снова
        watchdog.Interval = 3000;
        watchdog.Tick += delegate
        {
            try { if (Engine.AutoOn() && !Engine.WatcherRunning()) Engine.StartWatcher(); } catch { }
            UpdateState();
            if (form != null && !form.IsDisposed && form.Visible) form.RefreshState();
        };
        watchdog.Start();

        // Сигнал от второй копии программы: «покажи окно»
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var t = new Thread(delegate ()
        {
            while (true)
            {
                showEvent.WaitOne();
                try { invoker.BeginInvoke((Action)delegate { ShowWindow(false); }); } catch { return; }
            }
        });
        t.IsBackground = true;
        t.Start();

        if (showWindow) ShowWindow(false);

        if (justUpdated)
            tray.ShowBalloonTip(5000, global::MainForm.AppName, "Программа обновлена до версии " + Updater.Version + ".", ToolTipIcon.Info);

        // Тихая проверка обновлений: через 20 секунд после запуска, потом раз в 12 часов
        if (!Paths.Demo)
        {
            updateTimer.Interval = 20000;
            updateTimer.Tick += delegate { updateTimer.Interval = 12 * 60 * 60 * 1000; CheckUpdates(false); };
            updateTimer.Start();
        }
    }

    // manual = нажали кнопку: тогда сообщаем и «обновлений нет», и ошибки
    public void CheckUpdates(bool manual)
    {
        if (checking) return;
        checking = true;
        if (form != null && !form.IsDisposed) form.SetUpdateButton("Проверяю…", false);
        var th = new Thread(delegate ()
        {
            Updater.Release r = null; string err = null;
            try { r = Updater.Latest(); } catch (Exception ex) { err = ex.Message; }
            try { invoker.BeginInvoke((Action)delegate { OnChecked(manual, r, err); }); } catch { }
        });
        th.IsBackground = true;
        th.Start();
    }

    void OnChecked(bool manual, Updater.Release r, string err)
    {
        checking = false;
        if (form != null && !form.IsDisposed) form.SetUpdateButton("Проверить обновления", true);
        if (err != null)
        {
            if (manual) MessageBox.Show("Не удалось проверить обновления:\n" + err + "\n\nПроверьте подключение к интернету.", global::MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!Updater.IsNewer(r))
        {
            if (manual) MessageBox.Show("У вас последняя версия: " + Updater.Version + ".", global::MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (manual) { PromptUpdate(r); return; }
        pendingUpdate = r;
        tray.ShowBalloonTip(10000, global::MainForm.AppName,
            "Доступна новая версия " + r.Tag.TrimStart('v') + ". Нажмите здесь, чтобы обновить.", ToolTipIcon.Info);
    }

    void PromptUpdate(Updater.Release r)
    {
        string notes = (r.Notes ?? "").Trim();
        if (notes.Length > 700) notes = notes.Substring(0, 700) + "…";
        var q = MessageBox.Show("Доступна новая версия: " + r.Tag.TrimStart('v') + " (у вас " + Updater.Version + ").\n\n" +
            (notes.Length > 0 ? "Что нового:\n" + notes + "\n\n" : "") +
            "Обновить сейчас? Программа перезапустится, настройки и журнал сохранятся.",
            global::MainForm.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (q != DialogResult.Yes) return;
        if (!Updater.CanWriteHere())
        {
            MessageBox.Show("Нет прав на запись в папку программы:\n" + Paths.AppDir + "\n\nСкачайте новую версию вручную:\n" + r.Page,
                global::MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (form != null && !form.IsDisposed) form.SetUpdateButton("Скачиваю…", false);
        var th = new Thread(delegate ()
        {
            string file = null, err = null;
            try { file = Updater.Download(r); } catch (Exception ex) { err = ex.Message; }
            try
            {
                invoker.BeginInvoke((Action)delegate
                {
                    if (err != null)
                    {
                        if (form != null && !form.IsDisposed) form.SetUpdateButton("Проверить обновления", true);
                        MessageBox.Show("Не удалось обновить:\n" + err, global::MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    Updater.ApplyAndRestart(file);
                    Exit();
                });
            }
            catch { }
        });
        th.IsBackground = true;
        th.Start();
    }

    static Icon Gray(Icon src)
    {
        var bmp = src.ToBitmap();
        var gray = new Bitmap(bmp.Width, bmp.Height);
        using (var g = Graphics.FromImage(gray))
        {
            var cm = new ColorMatrix(new float[][] {
                new float[] { 0.3f, 0.3f, 0.3f, 0, 0 },
                new float[] { 0.59f, 0.59f, 0.59f, 0, 0 },
                new float[] { 0.11f, 0.11f, 0.11f, 0, 0 },
                new float[] { 0, 0, 0, 0.75f, 0 },
                new float[] { 0, 0, 0, 0, 1 } });
            var ia = new ImageAttributes(); ia.SetColorMatrix(cm);
            g.DrawImage(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
        }
        return Icon.FromHandle(gray.GetHicon());
    }

    public void UpdateState()
    {
        bool on = Engine.AutoOn();
        tray.Icon = on ? onIcon : offIcon;
        tray.Text = on ? global::MainForm.AppName + " — автосортировка «Загрузок» включена" : global::MainForm.AppName + " — автосортировка «Загрузок» выключена";
        itemAuto.Checked = on;
        itemAuto.Text = on ? "Автосортировка включена (нажмите, чтобы выключить)" : "Автосортировка выключена (нажмите, чтобы включить)";
    }

    void ToggleFromTray()
    {
        bool on = !Engine.AutoOn();
        try { Engine.SetAuto(on); } catch (Exception ex) { MessageBox.Show(ex.Message, global::MainForm.AppName); }
        UpdateState();
        if (form != null && !form.IsDisposed) form.RefreshState();
        tray.ShowBalloonTip(3000, global::MainForm.AppName,
            on ? "Автосортировка включена." : "Автосортировка выключена. Файлы больше не переносятся сами.", ToolTipIcon.Info);
        // Если окна нет и сортировка выключена — программе незачем висеть в трее
        if (!on && (form == null || form.IsDisposed || !form.Visible)) Exit();
    }

    public void ShowWindow(bool journal)
    {
        if (form == null || form.IsDisposed)
        {
            form = new global::MainForm();
            form.FormClosing += OnFormClosing;
            form.FormClosed += delegate { if (!exiting && !Engine.AutoOn()) Exit(); };
        }
        form.Show();
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        form.Activate();
        if (journal) form.ShowJournal();
        form.OpenPassedFolder();
    }

    void OnFormClosing(object sender, FormClosingEventArgs e)
    {
        // Пока работает автосортировка, крестик прячет окно в трей
        if (!exiting && e.CloseReason == CloseReason.UserClosing && Engine.AutoOn())
        {
            e.Cancel = true;
            form.Hide();
            if (!balloonShown)
            {
                tray.ShowBalloonTip(5000, global::MainForm.AppName,
                    "Автосортировка работает в фоне. Иконка — в трее рядом с часами: правый клик → «Выход» или выключить автосортировку.",
                    ToolTipIcon.Info);
                balloonShown = true;
            }
        }
    }

    public void Exit()
    {
        if (exiting) return;
        exiting = true;
        watchdog.Stop();
        updateTimer.Stop();
        try { Engine.StopWatcher(); } catch { }
        tray.Visible = false;
        tray.Dispose();
        if (form != null && !form.IsDisposed) form.Close();
        ExitThread();
    }
}
