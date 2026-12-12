using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Butler.Windows.Infrastructure;
using Butler.Windows.Interop;
using Butler.Windows.Models;
using Butler.Windows.Services;

namespace Butler.Windows.Tray;

/// <summary>托盘常驻：显示悬浮窗、切状态、切权限、VPN、开机自启、退出。</summary>
public sealed class TrayController : IDisposable
{
    private readonly ButlerRuntime _runtime;
    private readonly Action _show;
    private readonly Action _exit;
    private readonly IAppLog? _log;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statesMenu;
    private readonly ToolStripMenuItem _permissionMenu;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly Icon _icon;
    private bool _disposed;

    public TrayController(ButlerRuntime runtime, Action show, Action exit, IAppLog? log = null)
    {
        _runtime = runtime;
        _show = show;
        _exit = exit;
        _log = log;

        _icon = CreateIcon();

        _menu = new ContextMenuStrip { ShowImageMargin = false, Font = new Font("Microsoft YaHei UI", 9f) };
        _menu.Items.Add(new ToolStripMenuItem("显示 Butler", null, (_, _) => _show()));
        _menu.Items.Add(new ToolStripSeparator());

        _statesMenu = new ToolStripMenuItem("切换状态");
        _menu.Items.Add(_statesMenu);

        _permissionMenu = new ToolStripMenuItem("AI 权限");
        _menu.Items.Add(_permissionMenu);
        BuildPermissionMenu();

        var vpnMenu = new ToolStripMenuItem("VPN");
        vpnMenu.DropDownItems.Add(new ToolStripMenuItem("测速并切换节点", null, async (_, _) => await RunVpnAsync()));
        vpnMenu.DropDownItems.Add(new ToolStripMenuItem("开启 VPN", null, async (_, _) => await SetVpnAsync(true)));
        vpnMenu.DropDownItems.Add(new ToolStripMenuItem("关闭 VPN", null, async (_, _) => await SetVpnAsync(false)));
        _menu.Items.Add(vpnMenu);

        _menu.Items.Add(new ToolStripMenuItem("显示 Butler", null, (_, _) => _show()));
        _menu.Items.Add(new ToolStripSeparator());

        _autoStartItem = new ToolStripMenuItem("开机自启")
        {
            CheckOnClick = true,
            Checked = runtime.Settings.AutoStart
        };
        _autoStartItem.Click += (_, _) => ToggleAutoStart();
        _menu.Items.Add(_autoStartItem);

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("退出 Butler", null, (_, _) => _exit()));

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Visible = true,
            Text = "Butler Intelligence",
            ContextMenuStrip = _menu
        };
        _notifyIcon.DoubleClick += (_, _) => _show();
        _notifyIcon.BalloonTipClicked += (_, _) => _show();

        RefreshStates();
    }

    public void RefreshStates()
    {
        if (_disposed)
            return;

        void Rebuild()
        {
            _statesMenu.DropDownItems.Clear();
            foreach (var state in _runtime.States)
            {
                var item = new ToolStripMenuItem(state.Name)
                {
                    Checked = state.Id == _runtime.CurrentState.Id,
                    CheckOnClick = false
                };
                item.Click += async (_, _) =>
                {
                    try
                    {
                        await _runtime.SwitchStateAsync(state.Id);
                    }
                    catch (Exception ex)
                    {
                        _log?.Warn($"从托盘切换状态失败（{state.Name}）：{ex.Message}");
                    }
                };
                _statesMenu.DropDownItems.Add(item);
            }

            _autoStartItem.Checked = _runtime.Settings.AutoStart;
            UpdatePermissionChecks();
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;

        if (dispatcher.CheckAccess())
            Rebuild();
        else
            dispatcher.BeginInvoke(Rebuild);
    }

    public void ShowBalloon(string title, string text)
    {
        if (_disposed)
            return;

        try
        {
            _notifyIcon.ShowBalloonTip(5000, title, Trim(text, 200), ToolTipIcon.Info);
        }
        catch
        {
            // 托盘气泡失败不影响主流程。
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }

    private void BuildPermissionMenu()
    {
        foreach (var mode in new[]
                 {
                     AiPermissionMode.ReadOnly,
                     AiPermissionMode.SemiAuto,
                     AiPermissionMode.FullAuto
                 })
        {
            var label = mode switch
            {
                AiPermissionMode.ReadOnly => "只读（只建议）",
                AiPermissionMode.SemiAuto => "半自动",
                _ => "全自动"
            };
            var item = new ToolStripMenuItem(label) { Tag = mode };
            item.Click += (_, _) =>
            {
                _runtime.UpdateSettings(s => s.Permission = mode);
                UpdatePermissionChecks();
            };
            _permissionMenu.DropDownItems.Add(item);
        }
    }

    private void UpdatePermissionChecks()
    {
        foreach (ToolStripMenuItem item in _permissionMenu.DropDownItems)
        {
            if (item.Tag is AiPermissionMode mode)
                item.Checked = _runtime.Settings.Permission == mode;
        }
    }

    private void ToggleAutoStart()
    {
        var ok = _runtime.SetAutostart(_autoStartItem.Checked);
        if (ok)
        {
            _runtime.UpdateSettings(s => s.AutoStart = _autoStartItem.Checked);
            return;
        }

        _autoStartItem.Checked = !_autoStartItem.Checked;
        ShowBalloon("开机自启", "设置失败：请确认当前是直接运行的 Butler.exe（而不是 dotnet 调试方式）。");
    }

    private async Task SetVpnAsync(bool enabled)
    {
        if (!enabled)
        {
            var answer = MessageBox.Show(
                "关闭 VPN 属于高风险操作，确定要关闭吗？",
                "Butler · 确认",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
                return;
        }

        try
        {
            var message = await _runtime.SetVpnEnabledAsync(enabled);
            ShowBalloon("VPN", message);
        }
        catch (Exception ex)
        {
            ShowBalloon("VPN", ex.Message);
        }
    }

    private async Task RunVpnAsync()
    {
        try
        {
            var message = await _runtime.SelectFastestVpnNodeAsync();
            ShowBalloon("VPN", message);
        }
        catch (Exception ex)
        {
            ShowBalloon("VPN", ex.Message);
        }
    }

    private static string Trim(string text, int max) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty
            : text.Length <= max ? text : text[..max] + "…";

    private static Icon CreateIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("Assets/Butler.ico", UriKind.Relative));
            if (resource?.Stream is not null)
            {
                using var stream = resource.Stream;
                using var embedded = new Icon(stream);
                return (Icon)embedded.Clone();
            }
        }
        catch
        {
            // 退回到运行时绘制。
        }

        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Color.Transparent);

        using var brush = new SolidBrush(Color.FromArgb(124, 92, 255));
        graphics.FillEllipse(brush, 1, 1, 30, 30);

        using var font = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel);
        graphics.DrawString("B", font, Brushes.White, new PointF(9, 3));

        var handle = bitmap.GetHicon();
        try
        {
            using var source = Icon.FromHandle(handle);
            return (Icon)source.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(handle);
        }
    }
}
