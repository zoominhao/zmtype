using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using ZMType.App.Views;
using ZMType.Core;

namespace ZMType.App.Services;

internal sealed class TrayService : IDisposable
{
    private readonly AppCoordinator _coordinator;
    private readonly Action _onExit;
    private readonly NotifyIcon _notifyIcon;
    private readonly TrayPopupWindow _popupWindow;
    private readonly Icon? _loadedIcon;

    public TrayService(AppCoordinator coordinator, Action onExit)
    {
        _coordinator = coordinator;
        _onExit = onExit;
        _popupWindow = new TrayPopupWindow(coordinator, onExit);
        _loadedIcon = LoadAppIcon();

        _notifyIcon = new NotifyIcon
        {
            Icon = _loadedIcon ?? SystemIcons.Application,
            Visible = true,
            Text = BuildTooltipText()
        };

        _notifyIcon.MouseClick += OnTrayMouseClick;
        _notifyIcon.MouseDoubleClick += OnTrayDoubleClick;
        _notifyIcon.ContextMenuStrip = BuildContextMenu();

        _coordinator.SettingsChanged += RefreshTray;
    }

    private void RefreshTray()
    {
        _notifyIcon.Text = BuildTooltipText();
        _notifyIcon.ContextMenuStrip = BuildContextMenu();
        if (_popupWindow.IsVisible)
        {
            _popupWindow.RefreshState();
        }
    }

    private string BuildTooltipText()
    {
        var mode = _coordinator.Settings.AutoTriggerEnabled ? "自动浮窗开" : "仅快捷键";
        var raw = $"ZMType · {_coordinator.Settings.ActiveModelLabel} ({mode})";
        // NotifyIcon.Text has a hard 63-character Win32 limit
        return raw.Length <= 63 ? raw : raw[..62] + "…";
    }

    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip();
        var s = _coordinator.Settings;

        var titleItem = new ToolStripMenuItem($"ZMType · {s.ActiveModelLabel}") { Enabled = false };
        menu.Items.Add(titleItem);
        menu.Items.Add(new ToolStripSeparator());

        var autoItem = new ToolStripMenuItem("停顿自动浮窗")
        {
            Checked = s.AutoTriggerEnabled,
            CheckOnClick = true
        };
        autoItem.Click += (_, _) =>
        {
            _coordinator.Settings.AutoTriggerEnabled = autoItem.Checked;
            _coordinator.SaveSettings();
        };
        menu.Items.Add(autoItem);

        var toneMenu = new ToolStripMenuItem("默认语气");
        foreach (var tone in Enum.GetValues<WritingTone>())
        {
            var tItem = new ToolStripMenuItem(tone.ShortLabel())
            {
                Checked = s.DefaultTone == tone
            };
            var captured = tone;
            tItem.Click += (_, _) =>
            {
                _coordinator.Settings.DefaultTone = captured;
                _coordinator.SaveSettings();
            };
            toneMenu.DropDownItems.Add(tItem);
        }
        menu.Items.Add(toneMenu);

        menu.Items.Add(new ToolStripSeparator());

        var appsItem = new ToolStripMenuItem($"启用应用 ({s.EnabledAppsSummary})…");
        appsItem.Click += (_, _) => _coordinator.OpenSettingsWindow(selectAppsTab: true);
        menu.Items.Add(appsItem);

        var settingsItem = new ToolStripMenuItem("设置…");
        settingsItem.Click += (_, _) => _coordinator.OpenSettingsWindow();
        menu.Items.Add(settingsItem);

        var exitItem = new ToolStripMenuItem("退出 ZMType");
        exitItem.Click += (_, _) => _onExit();
        menu.Items.Add(exitItem);

        return menu;
    }

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }
        if (_popupWindow.IsVisible)
        {
            _popupWindow.Hide();
        }
        else
        {
            _popupWindow.ShowNearTray();
        }
    }

    private void OnTrayDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _popupWindow.Hide();
            _coordinator.OpenSettingsWindow();
        }
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Resources/AppIcon.ico"));
            if (streamInfo?.Stream is not null)
            {
                using var s = streamInfo.Stream;
                return new Icon(s);
            }
        }
        catch
        {
            // Fallback to default icon
        }
        return null;
    }

    public void Dispose()
    {
        _coordinator.SettingsChanged -= RefreshTray;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _loadedIcon?.Dispose();
        _popupWindow.Close();
    }
}
