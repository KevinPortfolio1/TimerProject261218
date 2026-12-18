using System.Globalization;

var bootTime = DateTimeOffset.Now;

// 已知下次目標開啟時間：2026/12/13 04:14:40
var nextTarget = DateTimeOffset.ParseExact(
    "2026/12/13 04:14:40",
    "yyyy/MM/dd HH:mm:ss",
    CultureInfo.InvariantCulture);

// 反推基準開啟時間（減去 36 小時 15 分鐘）
var anchorStartTime = nextTarget - TimeSpan.FromHours(36) - TimeSpan.FromMinutes(15);
var clock = new PeriodicTargetClock(anchorStartTime, "對應狩獵場 / 城鎮地圖顯示提示");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

Console.CursorVisible = false;

int lastWidth = -1;
int lastHeight = -1;

try
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

    RenderFullScreenFrame(clock, bootTime, ref lastWidth, ref lastHeight);

    while (await timer.WaitForNextTickAsync(cts.Token))
    {
        RenderFullScreenFrame(clock, bootTime, ref lastWidth, ref lastHeight);
    }
}
catch (OperationCanceledException)
{
    // 按下 Ctrl + C 正常結束
}
finally
{
    Console.ResetColor();
    Console.CursorVisible = true;
    Console.WriteLine();
    Console.WriteLine("時鐘已停止。");
}

static void RenderFullScreenFrame(
    PeriodicTargetClock clock,
    DateTimeOffset bootTime,
    ref int lastWidth,
    ref int lastHeight)
{
    DateTimeOffset now = DateTimeOffset.Now;
    var state = clock.Evaluate(now);

    TimeSpan diff = state.NextTargetTime - now;
    if (diff < TimeSpan.Zero)
    {
        diff = TimeSpan.Zero;
    }

    int totalHours = (int)Math.Floor(diff.TotalHours);
    string countdownText = $"{totalHours:00} 小時 {diff.Minutes:00} 分 {diff.Seconds:00} 秒";

    (string badge, string statusDesc, ConsoleColor statusColor, ConsoleColor countdownColor) = state.Phase switch
    {
        EventPhase.Warning => ("[前 1 小時預告]", "即將刷新，請留意地圖提示", ConsoleColor.Yellow, ConsoleColor.Yellow),
        EventPhase.Active => ("[開啟中]", "事件進行中（持續 15 分鐘）", ConsoleColor.Green, ConsoleColor.Green),
        _ => ("[等待開啟]", "尚未進入前 1 小時預告區間", ConsoleColor.Cyan, ConsoleColor.Green)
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
        return;
    }

    if (windowWidth != lastWidth || windowHeight != lastHeight)
    {
        Console.Clear();
        lastWidth = windowWidth;
        lastHeight = windowHeight;
    }

    // 保留最右側 1 格緩衝，避免寫滿最後一欄觸發自動折行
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

    int availableMiddleRows = Math.Max(windowHeight - 3, rows.Count);
    int topBlankRows = Math.Max((availableMiddleRows - rows.Count) / 2, 0);

    Console.SetCursorPosition(0, 0);

    // 1. 上邊框
    WriteTopBorder(" 深淵黑洞目標時鐘 ", usableWidth);
    Console.WriteLine();

    int currentRow = 1;

    // 2. 上方空白填滿
    for (int i = 0; i < topBlankRows && currentRow < windowHeight - 1; i++, currentRow++)
    {
        WriteBlankFramedRow(usableWidth);
        Console.WriteLine();
    }

    // 3. 置中主體內容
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

    // 4. 下方空白填滿至倒數第 2 列
    while (currentRow < windowHeight - 1)
    {
        WriteBlankFramedRow(usableWidth);
        Console.WriteLine();
        currentRow++;
    }

    // 5. 最底列邊框（不換行，避免把畫面往上推）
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
    // ASCII 半形與 Unicode Box Drawing 框線字元多數佔 1 格寬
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