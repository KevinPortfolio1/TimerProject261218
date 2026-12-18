using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

var bootTime = DateTimeOffset.Now;

var (configDir, configFileName) = ResolveConfigurationSource(
    AppContext.BaseDirectory,
    "appsettings.json",
    "appseting.json");

var configuration = new ConfigurationBuilder()
    .SetBasePath(configDir)
    .AddJsonFile(configFileName, optional: false, reloadOnChange: true)
    .Build();

var stateLock = new Lock();
ClockConfig currentConfig = LoadClockConfig(configuration);
PeriodicTargetClock clock = CreateClock(currentConfig, bootTime);
string? configNotice = $"監聽來源：{Path.Combine(configDir, configFileName)}";
int lastWidth = -1;
int lastHeight = -1;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

Console.CursorVisible = false;

IDisposable? reloadRegistration = ChangeToken.OnChange(
    () => configuration.GetReloadToken(),
    () =>
    {
        try
        {
            ClockConfig updatedConfig = LoadClockConfig(configuration);
            PeriodicTargetClock updatedClock = CreateClock(updatedConfig, bootTime);

            lock (stateLock)
            {
                currentConfig = updatedConfig;
                clock = updatedClock;
                configNotice = $"已於 {DateTimeOffset.Now:HH:mm:ss} 重新載入 {configFileName}";
                lastWidth = -1;
                lastHeight = -1;
            }
        }
        catch (Exception ex)
        {
            lock (stateLock)
            {
                configNotice = $"設定重載失敗（保留舊設定）：{ex.Message}";
                lastWidth = -1;
                lastHeight = -1;
            }
        }
    });

try
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

    RenderSnapshot(ref clock, ref currentConfig, ref configNotice, bootTime, ref lastWidth, ref lastHeight, stateLock);

    while (await timer.WaitForNextTickAsync(cts.Token))
    {
        RenderSnapshot(ref clock, ref currentConfig, ref configNotice, bootTime, ref lastWidth, ref lastHeight, stateLock);
    }
}
catch (OperationCanceledException)
{
    // 按下 Ctrl + C 正常結束
}
finally
{
    reloadRegistration?.Dispose();
    Console.ResetColor();
    Console.CursorVisible = true;
    Console.WriteLine();
    Console.WriteLine("時鐘已停止。");
}

static (string Directory, string FileName) ResolveConfigurationSource(
    string baseDir,
    params string[] candidateFileNames)
{
    var dir = new DirectoryInfo(baseDir);
    while (dir is not null)
    {
        if (dir.GetFiles("*.sln").Length > 0 || dir.GetFiles("*.csproj").Length > 0)
        {
            foreach (string fileName in candidateFileNames)
            {
                string fullPath = Path.Combine(dir.FullName, fileName);
                if (File.Exists(fullPath))
                {
                    return (dir.FullName, fileName);
                }
            }
        }
        dir = dir.Parent;
    }

    foreach (string fileName in candidateFileNames)
    {
        string fullPath = Path.Combine(baseDir, fileName);
        if (File.Exists(fullPath))
        {
            return (baseDir, fileName);
        }
    }

    string searchedNames = string.Join(" / ", candidateFileNames);
    throw new FileNotFoundException($"找不到設定檔（{searchedNames}）。", Path.Combine(baseDir, candidateFileNames[0]));
}

static void RenderSnapshot(
    ref PeriodicTargetClock activeClock,
    ref ClockConfig activeConfig,
    ref string? notice,
    DateTimeOffset bootTime,
    ref int lastWidth,
    ref int lastHeight,
    Lock stateLock)
{
    PeriodicTargetClock snapshotClock;
    ClockConfig snapshotConfig;
    string? snapshotNotice;

    lock (stateLock)
    {
        snapshotClock = activeClock;
        snapshotConfig = activeConfig;
        snapshotNotice = notice;
    }

    RenderFullScreenFrame(snapshotClock, snapshotConfig, bootTime, snapshotNotice, ref lastWidth, ref lastHeight);
}

static ClockConfig LoadClockConfig(IConfiguration configuration)
{
    ClockConfig? config = configuration.GetSection("ClockConfig").Get<ClockConfig>();
    if (config is null || string.IsNullOrWhiteSpace(config.ReferenceTime))
    {
        throw new InvalidOperationException("缺少有效的 ClockConfig 設定區段或 ReferenceTime。");
    }

    return config;
}

static PeriodicTargetClock CreateClock(ClockConfig config, DateTimeOffset bootTime)
{
    TimeSpan activeDuration = TimeSpan.FromMinutes(Math.Max(config.ActiveDurationMinutes, 1));
    TimeSpan cooldownAfterEnd = TimeSpan.FromHours(Math.Max(config.CooldownHours, 0));
    TimeSpan warningLeadTime = TimeSpan.FromMinutes(Math.Max(config.WarningLeadMinutes, 0));
    TimeSpan fullCycle = activeDuration + cooldownAfterEnd;

    DateTimeOffset configuredAnchor = ParseReferenceTime(config.ReferenceTime, config.TimeZoneOffset);

    DateTimeOffset anchorStartTime = config.IsServerBootTime && bootTime > configuredAnchor
        ? AlignToTimeOfDay(bootTime, configuredAnchor)
        : configuredAnchor;

    DateTimeOffset? earliestTarget = config.WaitFullCycleOnBoot
        ? bootTime + fullCycle
        : null;

    return new PeriodicTargetClock(
        anchorStartTime: anchorStartTime,
        locationHint: config.LocationHint,
        activeDuration: activeDuration,
        cooldownAfterEnd: cooldownAfterEnd,
        warningLeadTime: warningLeadTime,
        earliestTargetTime: earliestTarget);
}

static DateTimeOffset AlignToTimeOfDay(DateTimeOffset currentBootTime, DateTimeOffset templateTime)
{
    DateTimeOffset candidate = new DateTimeOffset(
        currentBootTime.Year,
        currentBootTime.Month,
        currentBootTime.Day,
        templateTime.Hour,
        templateTime.Minute,
        templateTime.Second,
        templateTime.Offset);

    return candidate <= currentBootTime ? candidate : candidate.AddDays(-1);
}

static DateTimeOffset ParseReferenceTime(string referenceTime, string timeZoneOffset)
{
    TimeSpan offset = ParseUtcOffset(timeZoneOffset);
    DateTime localDt = DateTime.ParseExact(
        referenceTime,
        "yyyy/MM/dd HH:mm:ss",
        CultureInfo.InvariantCulture);

    return new DateTimeOffset(localDt, offset);
}

static TimeSpan ParseUtcOffset(string offsetText)
{
    if (string.IsNullOrWhiteSpace(offsetText) || offsetText.Equals("Z", StringComparison.OrdinalIgnoreCase))
    {
        return TimeSpan.Zero;
    }

    string normalized = offsetText.Trim();

    if (normalized.Length == 3 && (normalized[0] == '+' || normalized[0] == '-'))
    {
        normalized += ":00";
    }
    else if (normalized.Length == 5 && (normalized[0] == '+' || normalized[0] == '-'))
    {
        normalized = normalized[..3] + ":" + normalized[3..];
    }
    else if (normalized.Length == 5 && char.IsDigit(normalized[0]))
    {
        normalized = "+" + normalized;
    }
    else if (normalized.Length == 2 && char.IsDigit(normalized[0]))
    {
        normalized = "+" + normalized + ":00";
    }

    if (normalized.StartsWith('-'))
    {
        return TimeSpan.ParseExact(normalized, @"\-hh\:mm", CultureInfo.InvariantCulture);
    }

    string unsignedPart = normalized.StartsWith('+') ? normalized[1..] : normalized;
    return TimeSpan.ParseExact(unsignedPart, @"hh\:mm", CultureInfo.InvariantCulture);
}

static string FormatDuration(TimeSpan span)
{
    TimeSpan safe = span < TimeSpan.Zero ? TimeSpan.Zero : span;
    int totalHours = (int)Math.Floor(safe.TotalHours);
    return $"{totalHours:00} 小時 {safe.Minutes:00} 分 {safe.Seconds:00} 秒";
}

static void RenderFullScreenFrame(
    PeriodicTargetClock clock,
    ClockConfig config,
    DateTimeOffset bootTime,
    string? configNotice,
    ref int lastWidth,
    ref int lastHeight)
{
    DateTimeOffset now = DateTimeOffset.Now;
    EventScheduleState state = clock.Evaluate(now);

    string countdownText = FormatDuration(state.RemainingToTarget);
    string phaseRemainingText = FormatDuration(state.RemainingInCurrentPhase);

    (string badge, string statusDesc, ConsoleColor statusColor, ConsoleColor countdownColor) = state.Phase switch
    {
        EventPhase.Warning => (
            $"[前 {config.WarningLeadMinutes} 分鐘預告]",
            "即將刷新，請留意地圖提示",
            ConsoleColor.Yellow,
            ConsoleColor.Yellow),
        EventPhase.Active => (
            "[開啟中]",
            $"事件進行中（本輪剩餘 {phaseRemainingText}）",
            ConsoleColor.Green,
            ConsoleColor.Green),
        _ => (
            "[等待開啟]",
            $"尚未進入前 {config.WarningLeadMinutes} 分鐘預告區間",
            ConsoleColor.Cyan,
            ConsoleColor.Green)
    };

    int windowWidth;
    int windowHeight;
    try
    {
        windowWidth = Math.Max(Console.WindowWidth, 40);
        windowHeight = Math.Max(Console.WindowHeight, 14);
    }
    catch (IOException)
    {
        Console.Clear();
        Console.WriteLine($"目前時間：{now:yyyy/MM/dd（ddd）HH:mm:ss}");
        Console.WriteLine($"目標時間：{state.NextTargetTime:yyyy/MM/dd（ddd）HH:mm:ss}");
        Console.WriteLine($"目前狀態：{badge} {statusDesc}");
        Console.WriteLine($"地圖提示：{state.LocationHint}");
        Console.WriteLine($"距離下次開啟：{countdownText}");
        if (!string.IsNullOrWhiteSpace(configNotice))
        {
            Console.WriteLine($"設定狀態：{configNotice}");
        }
        return;
    }

    if (windowWidth != lastWidth || windowHeight != lastHeight)
    {
        Console.Clear();
        lastWidth = windowWidth;
        lastHeight = windowHeight;
    }

    int usableWidth = Math.Max(windowWidth - 1, 20);
    int innerWidth = Math.Max(usableWidth - 2, 10);

    int contentWidth = Math.Min(64, Math.Max(innerWidth - 4, 24));
    int leftPad = Math.Max((innerWidth - contentWidth) / 2, 1);
    int rightPad = Math.Max(innerWidth - leftPad - contentWidth, 0);

    const int labelWidth = 14;

    var rows = new List<(string Label, string Value, ConsoleColor Color, bool IsSection, bool IsSpacer)>
    {
        ("【時間資訊】", string.Empty, ConsoleColor.Gray, true, false),
        ("開機時間：", $"{bootTime:yyyy/MM/dd（ddd）HH:mm:ss}", ConsoleColor.DarkGray, false, false),
        ("目前時間：", $"{now:yyyy/MM/dd（ddd）HH:mm:ss}", ConsoleColor.White, false, false),
        ("目標時間：", $"{state.NextTargetTime:yyyy/MM/dd（ddd）HH:mm:ss}", ConsoleColor.Blue, false, false),
        (string.Empty, string.Empty, ConsoleColor.Gray, false, true),
        ("【狀態與倒數】", string.Empty, ConsoleColor.Gray, true, false),
        ("目前狀態：", $"{badge} {statusDesc}", statusColor, false, false),
        ("地圖提示：", state.LocationHint, statusColor, false, false),
        ("距離下次開啟：", countdownText, countdownColor, false, false)
    };

    if (!string.IsNullOrWhiteSpace(configNotice))
    {
        rows.Add((string.Empty, string.Empty, ConsoleColor.Gray, false, true));
        rows.Add(("設定狀態：", configNotice, ConsoleColor.DarkYellow, false, false));
    }

    int availableMiddleRows = Math.Max(windowHeight - 3, rows.Count);
    int topBlankRows = Math.Max((availableMiddleRows - rows.Count) / 2, 0);

    Console.SetCursorPosition(0, 0);

    WriteTopBorder(" 深淵黑洞目標時鐘 ", usableWidth);
    Console.WriteLine();

    int currentRow = 1;

    for (int i = 0; i < topBlankRows && currentRow < windowHeight - 1; i++, currentRow++)
    {
        WriteBlankFramedRow(usableWidth);
        Console.WriteLine();
    }

    foreach (var row in rows)
    {
        if (currentRow >= windowHeight - 1)
        {
            break;
        }

        WriteCenteredContentRow(row, leftPad, contentWidth, rightPad, labelWidth, usableWidth);
        Console.WriteLine();
        currentRow++;
    }

    while (currentRow < windowHeight - 1)
    {
        WriteBlankFramedRow(usableWidth);
        Console.WriteLine();
        currentRow++;
    }

    if (windowHeight >= 2)
    {
        WriteBottomBorder(" 按 Ctrl + C 結束 ", usableWidth);
    }
}

static void WriteTopBorder(string title, int usableWidth)
{
    Console.ResetColor();
    int innerCount = Math.Max(usableWidth - 2, 2);
    string clippedTitle = FitToWidth(title, Math.Max(innerCount - 2, 0));
    int titleWidth = GetDisplayWidth(clippedTitle);
    int leftDashes = Math.Max((innerCount - titleWidth) / 2, 1);
    int rightDashes = Math.Max(innerCount - leftDashes - titleWidth, 0);

    string line = "┌" + new string('─', leftDashes) + clippedTitle + new string('─', rightDashes) + "┐";
    Console.Write(FitToWidth(line, usableWidth));
}

static void WriteBottomBorder(string footer, int usableWidth)
{
    Console.ResetColor();
    int innerCount = Math.Max(usableWidth - 2, 2);
    string clippedFooter = FitToWidth(footer, Math.Max(innerCount - 2, 0));
    int footerWidth = GetDisplayWidth(clippedFooter);
    int leftDashes = Math.Max((innerCount - footerWidth) / 2, 1);
    int rightDashes = Math.Max(innerCount - leftDashes - footerWidth, 0);

    string line = "└" + new string('─', leftDashes) + clippedFooter + new string('─', rightDashes) + "┘";
    Console.Write(FitToWidth(line, usableWidth));
}

static void WriteBlankFramedRow(int usableWidth)
{
    Console.ResetColor();
    int innerCount = Math.Max(usableWidth - 2, 0);
    string line = "│" + new string(' ', innerCount) + "│";
    Console.Write(FitToWidth(line, usableWidth));
}

static void WriteCenteredContentRow(
    (string Label, string Value, ConsoleColor Color, bool IsSection, bool IsSpacer) row,
    int leftPad,
    int contentWidth,
    int rightPad,
    int labelWidth,
    int usableWidth)
{
    Console.ResetColor();
    Console.Write("│");
    Console.Write(new string(' ', leftPad));

    int usedContentWidth = 0;

    if (row.IsSpacer)
    {
        // 空白行
    }
    else if (row.IsSection)
    {
        string sec = FitToWidth(row.Label, contentWidth);
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.Write(sec);
        Console.ResetColor();
        usedContentWidth = GetDisplayWidth(sec);
    }
    else
    {
        string paddedLabel = PadRightByDisplayWidth(row.Label, labelWidth);
        string clippedLabel = FitToWidth(paddedLabel, contentWidth);
        Console.Write(clippedLabel);
        usedContentWidth += GetDisplayWidth(clippedLabel);

        int remainingForValue = Math.Max(contentWidth - usedContentWidth, 0);
        string clippedValue = FitToWidth(row.Value, remainingForValue);
        Console.ForegroundColor = row.Color;
        Console.Write(clippedValue);
        Console.ResetColor();
        usedContentWidth += GetDisplayWidth(clippedValue);
    }

    int innerPadRight = Math.Max(contentWidth - usedContentWidth, 0);
    if (innerPadRight > 0)
    {
        Console.Write(new string(' ', innerPadRight));
    }

    if (rightPad > 0)
    {
        Console.Write(new string(' ', rightPad));
    }

    Console.Write("│");

    int printedSoFar = 1 + leftPad + contentWidth + rightPad + 1;
    if (printedSoFar < usableWidth)
    {
        Console.Write(new string(' ', usableWidth - printedSoFar));
    }
}

static int GetCharWidth(char ch)
{
    if (ch <= 0x7F || (ch >= '\u2500' && ch <= '\u257F'))
    {
        return 1;
    }

    return 2;
}

static int GetDisplayWidth(string text)
{
    int width = 0;
    foreach (char ch in text)
    {
        width += GetCharWidth(ch);
    }
    return width;
}

static string PadRightByDisplayWidth(string text, int targetWidth)
{
    int currentWidth = GetDisplayWidth(text);
    if (currentWidth >= targetWidth)
    {
        return text;
    }

    return text + new string(' ', targetWidth - currentWidth);
}

static string FitToWidth(string text, int maxWidth)
{
    if (maxWidth <= 0 || string.IsNullOrEmpty(text))
    {
        return string.Empty;
    }

    int current = 0;
    int index = 0;
    while (index < text.Length)
    {
        int charWidth = GetCharWidth(text[index]);
        if (current + charWidth > maxWidth)
        {
            break;
        }
        current += charWidth;
        index++;
    }

    return text[..index];
}

public sealed record ClockConfig(
    string ReferenceTime,
    string TimeZoneOffset,
    bool IsServerBootTime,
    bool WaitFullCycleOnBoot,
    string LocationHint,
    int ActiveDurationMinutes,
    int CooldownHours,
    int WarningLeadMinutes);