using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// QR-login popup for one music platform source. State machine, driven
/// by the companion's poll answers (only the status field matters):
/// waiting → scanned → success / expired. Polls at the companion's
/// own web UI cadence (soda 2000 ms, the rest 2200 ms — see
/// MusicQrLoginRules.PollIntervalMs), first poll immediately after
/// create, counts down to the session's ExpiresAtSeconds (never
/// hard-coded here), and on success re-checks the logged-in sources
/// once before telling the caller: a scan the re-check cannot see is
/// reported as exactly that, never as a confirmed login. Closing the
/// window (cancel / success / owner gone) stops polling and the
/// countdown.
///
/// Two sources bend the base shape (2026-12-02, invest-soda-qr.md):
/// soda may divert a scanned poll into an SMS branch (need_sms) —
/// polling stops and the SMS panel drives send_code / validate /
/// up_sms actions through the same check endpoint with composite
/// keys — and its waiting answers carry a literal "success" message,
/// so soda's waiting line never shows the raw message. qq_wx (WeChat
/// scan for QQ Music) returns a REMOTE https QR image that must be
/// downloaded to display, and its cookie lands on qq, so the success
/// re-check and the caller's row refill both key on qq.
/// </summary>
public partial class MusicQrLoginWindow : Window
{
    private readonly MusicOnlineService _service;
    private readonly string _source;
    private readonly string _statusSource;
    private readonly TimeSpan _pollInterval;
    private readonly Action<string, bool>? _onConfirmed;
    private readonly DispatcherTimer _countdownTimer;
    private CancellationTokenSource? _sessionCts;
    private DateTimeOffset _expiresAt;
    private bool _finished;

    // Soda SMS branch state (meaningful only while _inSmsMode).
    private string _baseKey = string.Empty;
    private bool _inSmsMode;
    private bool _smsBusy;
    private bool _smsUpMode;
    private string _smsEncryptUid = string.Empty;
    private string _smsVerifyParams = string.Empty;

    /// <param name="onConfirmed">
    /// Invoked once on the UI thread when the companion reports
    /// success, with the settings-page status line to show and whether
    /// the follow-up logged-sources re-check actually saw the source.
    /// </param>
    public MusicQrLoginWindow(
        MusicOnlineService service,
        string source,
        Action<string, bool>? onConfirmed = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _source = source;
        _statusSource = MusicQrLoginRules.CookieSourceFor(source);
        _pollInterval = TimeSpan.FromMilliseconds(MusicQrLoginRules.PollIntervalMs(source));
        _onConfirmed = onConfirmed;
        InitializeComponent();
        TitleText.Text = $"扫码登录 · {MusicOnlineRules.SourceLabel(source)}";
        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += CountdownTimer_Tick;
        Loaded += async (_, _) => await StartSessionAsync();
    }

    private bool IsSoda => string.Equals(_source, "soda", StringComparison.OrdinalIgnoreCase);

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        await StartSessionAsync();

    protected override void OnClosed(EventArgs e)
    {
        _finished = true;
        _countdownTimer.Stop();
        _sessionCts?.Cancel();
        _sessionCts?.Dispose();
        _sessionCts = null;
        base.OnClosed(e);
    }

    private async Task StartSessionAsync()
    {
        _sessionCts?.Cancel();
        _sessionCts?.Dispose();
        _sessionCts = new CancellationTokenSource();
        var token = _sessionCts.Token;
        _finished = false;
        _inSmsMode = false;
        _smsBusy = false;
        SmsPanel.Visibility = Visibility.Collapsed;
        RefreshButton.Visibility = Visibility.Collapsed;
        QrImage.Source = null;
        SetStatus("正在出码…");
        CountdownText.Text = string.Empty;

        MusicQrSession? session;
        try
        {
            session = await _service.QrCreateAsync(_source, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (token.IsCancellationRequested || _finished)
        {
            return;
        }
        if (session is null)
        {
            SetStatus("出码失败：跟班没有返回二维码（引擎未运行，或管理员未登录）。");
            RefreshButton.Visibility = Visibility.Visible;
            return;
        }
        _baseKey = session.Key;

        BitmapSource? image;
        if (!string.IsNullOrWhiteSpace(session.ImageUrl))
        {
            image = QrCodeImage.FromDataUri(session.ImageUrl);
            if (image is null && MusicQrLoginRules.IsRemoteImageUrl(session.ImageUrl))
            {
                // qq_wx: the QR lives at a remote https URL. Download
                // and show THOSE bytes — never re-render the
                // qrconnect URL locally (its scannability unverified).
                SetStatus("正在取二维码图…");
                var bytes = await _service.DownloadImageBytesAsync(session.ImageUrl, token);
                if (token.IsCancellationRequested || _finished)
                {
                    return;
                }
                image = QrCodeImage.FromBytes(bytes);
                if (image is null)
                {
                    SetStatus("出码失败：二维码图下载失败，请点刷新重试。");
                    RefreshButton.Visibility = Visibility.Visible;
                    return;
                }
            }
        }
        else
        {
            image = QrCodeImage.FromText(session.Url);
        }
        if (image is null)
        {
            SetStatus("出码失败：二维码内容无法显示。");
            RefreshButton.Visibility = Visibility.Visible;
            return;
        }
        QrImage.Source = image;

        // The companion's own deadline rules; a missing value falls
        // back to the two verified shapes (qq 120 s, the rest 300 s).
        _expiresAt = session.ExpiresAtSeconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds(session.ExpiresAtSeconds)
            : DateTimeOffset.UtcNow + TimeSpan.FromSeconds(_statusSource == "qq" ? 120 : 300);
        _countdownTimer.Start();
        UpdateCountdown();
        SetStatus("等待扫码");
        _ = PollLoopAsync(session.Key, token);
    }

    private async Task PollLoopAsync(string key, CancellationToken token)
    {
        var silentMisses = 0;
        var firstPoll = true;
        while (!token.IsCancellationRequested && !_finished)
        {
            // The companion's own UI polls once immediately after
            // create, then on the interval.
            if (!firstPoll)
            {
                try
                {
                    await Task.Delay(_pollInterval, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            firstPoll = false;
            if (DateTimeOffset.UtcNow >= _expiresAt)
            {
                ShowExpired();
                return;
            }
            MusicQrPollResult? result;
            try
            {
                result = await _service.QrPollAsync(_source, key, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (token.IsCancellationRequested || _finished)
            {
                return;
            }
            if (result is null)
            {
                // A silent miss is not a verdict; only the deadline is.
                if (++silentMisses >= 5)
                {
                    SetStatus("轮询不到跟班，请检查在线引擎是否运行。");
                }
                continue;
            }
            silentMisses = 0;
            switch (result.Status)
            {
                case "waiting":
                    // Soda's waiting answers carry the literal string
                    // "success" in message (live-verified) — showing
                    // it would claim a login that has not happened.
                    SetStatus(IsSoda || string.IsNullOrWhiteSpace(result.Message)
                        ? "等待扫码"
                        : result.Message);
                    break;
                case "scanned":
                    if (IsSoda && MusicQrLoginRules.NeedsSms(result.ExtraJson))
                    {
                        EnterSmsMode(result);
                        return;
                    }
                    SetStatus("已扫，请在手机上确认");
                    break;
                case "success":
                    await HandleSuccessAsync();
                    return;
                case "expired":
                    ShowExpired();
                    return;
                default:
                    SetStatus(string.IsNullOrWhiteSpace(result.Message)
                        ? "扫码失败，请刷新后重试。"
                        : result.Message);
                    RefreshButton.Visibility = Visibility.Visible;
                    return;
            }
        }
    }

    // ------------------------------------------------------------------
    // Soda SMS branch. Entered from a scanned poll carrying
    // need_sms="true"; polling is stopped (the poll loop returns) and
    // the countdown is stopped with it — the upstream UI drops its
    // deadline handling here too, and the owner's pace on the phone
    // wins over a forced close. Every action reuses the check
    // endpoint with a composite key (MusicQrLoginRules.BuildSmsActionKey).
    // ------------------------------------------------------------------

    private void EnterSmsMode(MusicQrPollResult result)
    {
        _inSmsMode = true;
        _countdownTimer.Stop();
        CountdownText.Text = string.Empty;
        ApplySmsState(MusicQrLoginRules.ParseSmsState(result.ExtraJson), replace: true);
        if (string.IsNullOrWhiteSpace(_smsEncryptUid))
        {
            SetStatus("缺少短信验证参数，请刷新二维码重试。");
            RefreshButton.Visibility = Visibility.Visible;
            return;
        }
        ShowSmsPanel();
        SetStatus("需要短信验证");
    }

    /// <summary>
    /// Refreshes the stored SMS parameters from a newer answer:
    /// fields the companion omits keep their previous values (the
    /// upstream UI carries encrypt_uid / verify_params forward the
    /// same way).
    /// </summary>
    private void ApplySmsState(MusicQrSmsState state, bool replace)
    {
        if (replace || !string.IsNullOrWhiteSpace(state.EncryptUid))
        {
            _smsEncryptUid = state.EncryptUid;
        }
        if (replace || !string.IsNullOrWhiteSpace(state.VerifyParams))
        {
            _smsVerifyParams = state.VerifyParams;
        }
        _smsUpMode = state.IsUpSms;
        SmsHintText.Text = BuildSmsHint(state);
        SmsCodeBox.Visibility = state.IsUpSms ? Visibility.Collapsed : Visibility.Visible;
        SmsValidateButton.Visibility = state.IsUpSms ? Visibility.Collapsed : Visibility.Visible;
        SmsSendButton.Content = state.IsUpSms
            ? "我已发送"
            : state.NeedSmsCode ? "重新发送" : "发送验证码";
    }

    private static string BuildSmsHint(MusicQrSmsState state)
    {
        if (state.IsUpSms)
        {
            var mobile = string.IsNullOrWhiteSpace(state.Mobile) ? "绑定手机号" : state.Mobile;
            return $"请使用{mobile}发送短信「{state.UpSmsContent}」到 {state.UpSmsMobile}，发送后点击「我已发送」";
        }
        if (state.NeedSmsCode)
        {
            return string.IsNullOrWhiteSpace(state.Mobile)
                ? "验证码已发送，请输入收到的验证码"
                : $"验证码已发送到 {state.Mobile}，请输入收到的验证码";
        }
        return string.IsNullOrWhiteSpace(state.Mobile)
            ? "该账号需要短信验证：先点「发送验证码」"
            : $"该账号需要短信验证：验证码将发送到 {state.Mobile}";
    }

    private void ShowSmsPanel() => SmsPanel.Visibility = Visibility.Visible;

    private async void SmsSendButton_Click(object sender, RoutedEventArgs e) =>
        await RunSmsActionAsync(_smsUpMode ? "up_sms" : "send_code", null);

    private async void SmsValidateButton_Click(object sender, RoutedEventArgs e)
    {
        var code = SmsCodeBox.Text.Trim();
        if (code.Length == 0)
        {
            SetStatus("请先输入验证码。");
            return;
        }
        await RunSmsActionAsync("validate", code);
    }

    private async Task RunSmsActionAsync(string action, string? code)
    {
        if (_smsBusy || !_inSmsMode || _finished)
        {
            return;
        }
        var key = MusicQrLoginRules.BuildSmsActionKey(
            _baseKey, action, _smsEncryptUid, _smsVerifyParams, code);
        if (key is null)
        {
            SetStatus("缺少短信验证参数，请刷新二维码重试。");
            return;
        }
        var token = _sessionCts?.Token ?? default;
        _smsBusy = true;
        SmsSendButton.IsEnabled = false;
        SmsValidateButton.IsEnabled = false;
        MusicQrPollResult? result;
        try
        {
            result = await _service.QrPollAsync(_source, key, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _smsBusy = false;
            if (!_finished)
            {
                SmsSendButton.IsEnabled = true;
                SmsValidateButton.IsEnabled = true;
            }
        }
        if (token.IsCancellationRequested || _finished || !_inSmsMode)
        {
            return;
        }
        if (result is null)
        {
            SetStatus("联系不上跟班，请稍后再试。");
            return;
        }
        switch (result.Status)
        {
            case "success":
                await HandleSuccessAsync();
                return;
            case "failed":
                SetStatus(string.IsNullOrWhiteSpace(result.Message)
                    ? action == "validate" ? "验证码错误，请重试。" : "验证码发送失败，请重试。"
                    : result.Message);
                return;
            default:
                // Any other answer re-renders the SMS panel from the
                // fresh extra (send_code success lands here with
                // need_sms_code=true once the code is out).
                if (result.ExtraJson is not null)
                {
                    ApplySmsState(MusicQrLoginRules.ParseSmsState(result.ExtraJson), replace: false);
                }
                SetStatus(action == "validate"
                    ? string.IsNullOrWhiteSpace(result.Message) ? "验证码错误，请重试。" : result.Message
                    : _smsUpMode ? "还没查到上行短信，请确认已发送后再点一次。" : "验证码已发送，请输入验证码");
                return;
        }
    }

    private async Task HandleSuccessAsync()
    {
        _finished = true;
        _countdownTimer.Stop();
        SetStatus("扫码已确认，正在复核登录态…");
        CountdownText.Text = string.Empty;
        IReadOnlyList<string> logged;
        try
        {
            logged = await _service.GetLoggedSourcesAsync();
        }
        catch (Exception)
        {
            logged = [];
        }
        // qq_wx's cookie lands on qq — the re-check keys on the
        // cookie source, never on the QR source.
        var label = MusicOnlineRules.SourceLabel(_statusSource);
        var verified = logged.Contains(_statusSource, StringComparer.OrdinalIgnoreCase);
        _onConfirmed?.Invoke(
            verified
                ? $"{label} 已登录（以复核为准）"
                : "扫码已确认，登录态复核未见",
            verified);
        Close();
    }

    private void ShowExpired()
    {
        _finished = true;
        _countdownTimer.Stop();
        CountdownText.Text = string.Empty;
        SetStatus("已过期，点刷新重出码");
        RefreshButton.Visibility = Visibility.Visible;
    }

    private void CountdownTimer_Tick(object? sender, EventArgs e) => UpdateCountdown();

    private void UpdateCountdown()
    {
        if (_finished || _inSmsMode)
        {
            return;
        }
        var remaining = _expiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            ShowExpired();
            return;
        }
        CountdownText.Text = $"剩余 {Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds))} 秒";
    }

    private void SetStatus(string text) => StatusText.Text = text;
}
