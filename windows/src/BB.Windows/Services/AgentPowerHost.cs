using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BB.Infra;
using BB.Jobs;
using Microsoft.Win32.SafeHandles;

namespace BB.Windows.Services;

/// <summary>
/// The Windows half of the agent's hands (BB.Core AgentPower):
///  • code runs at LOW integrity inside a job object: it can only write where the
///    job folder is labelled low, Windows blocks it from sending input or window
///    messages to normal apps (UIPI + job UI limits), it can't touch the clipboard,
///    and closing the job kills every process it started;
///  • charts and PDF pages are drawn with WPF (Persian shapes correctly);
///  • subject cut-out reuses the 3D picture cutter;
///  • opening files, File Explorer and the approval prompt.
/// </summary>
public static class AgentPowerHost
{
    public static void Install(Dispatcher dispatcher)
    {
        AgentPower.FfmpegPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        AgentPower.SandboxedRunner = RunLowIntegrityAsync;
        AgentPower.ChartRenderer = (type, title, labels, series, output) => dispatcher.Invoke(() => DrawChart(type, title, labels, series, output));
        AgentPower.PdfRenderer = (markdown, title, output) => dispatcher.InvokeAsync(() => WritePdf(markdown, title, output)).Task;
        AgentPower.SubjectCutter = (input, output) => dispatcher.Invoke(() => CutOut(input, output));
        AgentPower.OpenFileHandler = (path, reveal) => dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (reveal) { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
                else { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            }
            catch (Exception exception) { Log.Error("Couldn't open a job file", exception); }
        });
        AgentPower.ApprovalHandler = (title, message) => dispatcher.InvokeAsync(() =>
            (Application.Current?.MainWindow is { IsVisible: true } owner
                ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, MessageBoxOptions.DefaultDesktopOnly)) == MessageBoxResult.Yes).Task;
    }

    // MARK: Low-integrity sandbox

    private const uint TOKEN_DUPLICATE = 0x0002, TOKEN_QUERY = 0x0008, TOKEN_ASSIGN_PRIMARY = 0x0001, TOKEN_ADJUST_DEFAULT = 0x0080, TOKEN_ADJUST_SESSIONID = 0x0100;
    private const int SecurityImpersonation = 2, TokenPrimary = 1, TokenIntegrityLevel = 25;
    private const uint SE_GROUP_INTEGRITY = 0x20;
    private const uint CREATE_NO_WINDOW = 0x08000000, CREATE_UNICODE_ENVIRONMENT = 0x00000400, CREATE_SUSPENDED = 0x00000004;
    private const int STARTF_USESTDHANDLES = 0x100, STARTF_USESHOWWINDOW = 0x1;
    private const uint HANDLE_FLAG_INHERIT = 1;
    private const int JobObjectBasicUIRestrictions = 4, JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
    // handles, read/write clipboard, system parameters, display settings, global atoms, desktop, exit windows
    private const uint UI_LIMITS = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x20 | 0x40 | 0x80;

    [StructLayout(LayoutKind.Sequential)] private struct SID_AND_ATTRIBUTES { public IntPtr Sid; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct TOKEN_MANDATORY_LABEL { public SID_AND_ATTRIBUTES Label; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)] private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }
    [StructLayout(LayoutKind.Sequential)] private struct JOBOBJECT_BASIC_UI_RESTRICTIONS { public uint UIRestrictionsClass; }
    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IO_COUNTERS { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation; public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int impersonation, int type, out IntPtr newToken);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSidToSid(string sid, out IntPtr sidPointer);
    [DllImport("advapi32.dll")] private static extern int GetLengthSid(IntPtr sid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref TOKEN_MANDATORY_LABEL info, int length);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(IntPtr token, string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string currentDirectory, ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out IntPtr read, out IntPtr write, ref SECURITY_ATTRIBUTES attributes, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_BASIC_UI_RESTRICTIONS info, int length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

    private static readonly HashSet<string> labelledFolders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lets low-integrity programs write in the job folder (and nowhere else in the profile).</summary>
    private static void LabelFolderLow(string folder)
    {
        lock (labelledFolders)
        {
            if (labelledFolders.Contains(folder)) { return; }
            using var icacls = Process.Start(new ProcessStartInfo("icacls.exe")
            {
                ArgumentList = { folder, "/setintegritylevel", "(OI)(CI)low", "/T", "/C", "/Q" },
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            icacls?.WaitForExit(15000);
            labelledFolders.Add(folder);
        }
    }

    private static string QuoteArgument(string argument) =>
        argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? argument : "\"" + argument.Replace("\\\"", "\\\\\"").Replace("\"", "\\\"") + "\"";

    private static async Task<(int ExitCode, string Output, bool TimedOut)> RunLowIntegrityAsync(ProcessStartInfo startInfo, string jobFolder, TimeSpan timeout, CancellationToken cancellationToken)
    {
        LabelFolderLow(jobFolder);
        IntPtr processToken = IntPtr.Zero, lowToken = IntPtr.Zero, sid = IntPtr.Zero, job = IntPtr.Zero, readPipe = IntPtr.Zero, writePipe = IntPtr.Zero, environment = IntPtr.Zero;
        var processInformation = default(PROCESS_INFORMATION);
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID, out processToken)
                || !DuplicateTokenEx(processToken, 0, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out lowToken)
                || !ConvertStringSidToSid("S-1-16-4096", out sid)) // low mandatory level
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            var label = new TOKEN_MANDATORY_LABEL { Label = new SID_AND_ATTRIBUTES { Sid = sid, Attributes = SE_GROUP_INTEGRITY } };
            if (!SetTokenInformation(lowToken, TokenIntegrityLevel, ref label, Marshal.SizeOf<TOKEN_MANDATORY_LABEL>() + GetLengthSid(sid)))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var security = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = 1 };
            if (!CreatePipe(out readPipe, out writePipe, ref security, 0)) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
            SetHandleInformation(readPipe, HANDLE_FLAG_INHERIT, 0);

            var environmentBlock = new StringBuilder();
            foreach (var pair in startInfo.Environment.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (pair.Value is not null) { environmentBlock.Append(pair.Key).Append('=').Append(pair.Value).Append('\0'); }
            }
            environmentBlock.Append('\0');
            environment = Marshal.StringToHGlobalUni(environmentBlock.ToString());

            var commandLine = new StringBuilder(QuoteArgument(startInfo.FileName));
            foreach (var argument in startInfo.ArgumentList) { commandLine.Append(' ').Append(QuoteArgument(argument)); }
            var startup = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                dwFlags = STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW,
                wShowWindow = 0,
                hStdInput = IntPtr.Zero,
                hStdOutput = writePipe,
                hStdError = writePipe,
            };
            if (!CreateProcessAsUser(lowToken, null, commandLine, IntPtr.Zero, IntPtr.Zero, true,
                    CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED, environment, startInfo.WorkingDirectory, ref startup, out processInformation))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            CloseHandle(writePipe);
            writePipe = IntPtr.Zero;

            // A job object: no UI access to other apps, and everything dies with it.
            job = CreateJobObject(IntPtr.Zero, null);
            var ui = new JOBOBJECT_BASIC_UI_RESTRICTIONS { UIRestrictionsClass = UI_LIMITS };
            SetInformationJobObject(job, JobObjectBasicUIRestrictions, ref ui, Marshal.SizeOf<JOBOBJECT_BASIC_UI_RESTRICTIONS>());
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE } };
            SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
            if (!AssignProcessToJobObject(job, processInformation.hProcess))
            {
                TerminateProcessTree(processInformation.hProcess);
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            ResumeThread(processInformation.hThread);

            var output = new StringBuilder();
            using var pipeStream = new FileStream(new SafeFileHandle(readPipe, ownsHandle: true), FileAccess.Read, 4096, isAsync: false);
            readPipe = IntPtr.Zero;
            var reader = Task.Run(() =>
            {
                using var streamReader = new StreamReader(pipeStream, Encoding.UTF8);
                var buffer = new char[4096];
                int count;
                while ((count = streamReader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    lock (output) { if (output.Length < 400_000) { output.Append(buffer, 0, count); } }
                }
            }, CancellationToken.None);

            var deadline = DateTime.UtcNow + timeout;
            var timedOut = false;
            var processHandle = processInformation.hProcess;
            while (WaitForSingleObject(processHandle, 0) != 0)
            {
                if (cancellationToken.IsCancellationRequested || DateTime.UtcNow > deadline)
                {
                    timedOut = !cancellationToken.IsCancellationRequested;
                    TerminateJobObject(job, 1);
                    break;
                }
                await Task.Delay(150, CancellationToken.None);
            }
            await Task.WhenAny(reader, Task.Delay(3000, CancellationToken.None));
            cancellationToken.ThrowIfCancellationRequested();
            GetExitCodeProcess(processHandle, out var exitCode);
            lock (output) { return (timedOut ? -1 : unchecked((int)exitCode), output.ToString().TrimEnd(), timedOut); }
        }
        catch (Win32Exception exception)
        {
            Log.Error("Sandboxed run failed", exception);
            return (-1, "Brains couldn't start its safe code runner: " + exception.Message, false);
        }
        finally
        {
            if (job != IntPtr.Zero) { CloseHandle(job); } // kills anything still running
            if (processInformation.hThread != IntPtr.Zero) { CloseHandle(processInformation.hThread); }
            if (processInformation.hProcess != IntPtr.Zero) { CloseHandle(processInformation.hProcess); }
            if (writePipe != IntPtr.Zero) { CloseHandle(writePipe); }
            if (readPipe != IntPtr.Zero) { CloseHandle(readPipe); }
            if (environment != IntPtr.Zero) { Marshal.FreeHGlobal(environment); }
            if (sid != IntPtr.Zero) { LocalFree(sid); }
            if (lowToken != IntPtr.Zero) { CloseHandle(lowToken); }
            if (processToken != IntPtr.Zero) { CloseHandle(processToken); }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, uint exitCode);
    private static void TerminateProcessTree(IntPtr process) => TerminateProcess(process, 1);

    // MARK: Charts

    private static readonly Color[] palette = new[] { "#3380FF", "#22C55E", "#F5B400", "#FF3B4E", "#A855F7", "#14B8A6", "#F97316", "#64748B" }
        .Select(hex => (Color)ColorConverter.ConvertFromString(hex)).ToArray();

    private static FormattedText Text(string text, double size, Color color, bool bold = false) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, new SolidColorBrush(color), 1.0);

    private static bool DrawChart(string type, string title, IReadOnlyList<string> labels, IReadOnlyList<(string Name, double[] Values)> series, string output)
    {
        try
        {
            const int width = 1600, height = 1000;
            var ink = Color.FromRgb(17, 17, 20);
            var muted = Color.FromRgb(115, 115, 120);
            var grid = Color.FromRgb(230, 230, 232);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                if (title.Length > 0) { context.DrawText(Text(title, 46, ink, bold: true), new Point(80, 50)); }
                if (series.Count > 1 || type == "pie")
                {
                    var x = 80.0;
                    var entries = type == "pie" ? labels : series.Select(item => item.Name).ToList();
                    for (var index = 0; index < entries.Count && x < width - 200; index++)
                    {
                        context.DrawRectangle(new SolidColorBrush(palette[index % palette.Length]), null, new Rect(x, 128, 22, 22));
                        var label = Text(entries[index], 24, muted);
                        context.DrawText(label, new Point(x + 32, 122));
                        x += label.Width + 80;
                    }
                }
                if (type == "pie")
                {
                    var values = series[0].Values.Take(labels.Count).Select(value => Math.Max(0, value)).ToArray();
                    var total = values.Sum();
                    if (total > 0)
                    {
                        var center = new Point(width / 2.0, 590);
                        const double radius = 330;
                        var angle = -Math.PI / 2;
                        for (var index = 0; index < values.Length; index++)
                        {
                            var sweep = values[index] / total * 2 * Math.PI;
                            var start = new Point(center.X + Math.Cos(angle) * radius, center.Y + Math.Sin(angle) * radius);
                            var end = new Point(center.X + Math.Cos(angle + sweep) * radius, center.Y + Math.Sin(angle + sweep) * radius);
                            var figure = new PathFigure { StartPoint = center, IsClosed = true };
                            figure.Segments.Add(new LineSegment(start, false));
                            figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, sweep > Math.PI, SweepDirection.Clockwise, false));
                            context.DrawGeometry(new SolidColorBrush(palette[index % palette.Length]), null, new PathGeometry(new[] { figure }));
                            if (values[index] / total > 0.04)
                            {
                                var middle = angle + sweep / 2;
                                var percent = Text($"{values[index] / total * 100:0}%", 30, Colors.White, bold: true);
                                context.DrawText(percent, new Point(center.X + Math.Cos(middle) * radius * 0.68 - percent.Width / 2, center.Y + Math.Sin(middle) * radius * 0.68 - percent.Height / 2));
                            }
                            angle += sweep;
                        }
                    }
                }
                else
                {
                    var plot = new Rect(150, 190, width - 230, height - 330);
                    var all = series.SelectMany(item => item.Values).ToArray();
                    var maxValue = Math.Max(all.Max(), 0);
                    var minValue = Math.Min(all.Min(), 0);
                    var span = Math.Max(maxValue - minValue, 1e-9);
                    var step = Math.Pow(10, Math.Floor(Math.Log10(span / 5)));
                    var niceStep = new[] { 1, 2, 2.5, 5, 10 }.Select(factor => factor * step).FirstOrDefault(value => span / value <= 6, step * 10);
                    var top = Math.Ceiling(maxValue / niceStep) * niceStep;
                    var bottom = Math.Floor(minValue / niceStep) * niceStep;
                    double Y(double value) => plot.Bottom - (value - bottom) / Math.Max(top - bottom, 1e-9) * plot.Height;
                    static string Short(double value) => Math.Abs(value) switch
                    {
                        >= 1e9 => $"{value / 1e9:0.#}B",
                        >= 1e6 => $"{value / 1e6:0.#}M",
                        >= 1e4 => $"{value / 1e3:0}K",
                        _ => value == Math.Round(value) ? ((long)value).ToString(CultureInfo.InvariantCulture) : value.ToString("0.##", CultureInfo.InvariantCulture),
                    };
                    var gridPen = new Pen(new SolidColorBrush(grid), 2);
                    for (var tick = bottom; tick <= top + niceStep / 2; tick += niceStep)
                    {
                        context.DrawLine(gridPen, new Point(plot.Left, Y(tick)), new Point(plot.Right, Y(tick)));
                        var label = Text(Short(tick), 24, muted);
                        context.DrawText(label, new Point(plot.Left - 20 - label.Width, Y(tick) - label.Height / 2));
                    }
                    var slot = plot.Width / Math.Max(labels.Count, 1);
                    for (var index = 0; index < labels.Count; index++)
                    {
                        var shown = labels[index].Length > 14 ? labels[index][..13] + "…" : labels[index];
                        var label = Text(shown, 24, muted);
                        context.DrawText(label, new Point(plot.Left + slot * (index + 0.5) - label.Width / 2, plot.Bottom + 14));
                    }
                    if (type == "line")
                    {
                        for (var seriesIndex = 0; seriesIndex < series.Count; seriesIndex++)
                        {
                            var brush = new SolidColorBrush(palette[seriesIndex % palette.Length]);
                            var pen = new Pen(brush, 6) { LineJoin = PenLineJoin.Round };
                            var points = series[seriesIndex].Values.Take(labels.Count).Select((value, index) => new Point(plot.Left + slot * (index + 0.5), Y(value))).ToList();
                            for (var index = 1; index < points.Count; index++) { context.DrawLine(pen, points[index - 1], points[index]); }
                            foreach (var point in points) { context.DrawEllipse(brush, null, point, 9, 9); }
                        }
                    }
                    else
                    {
                        var groupWidth = slot * 0.7;
                        var barWidth = groupWidth / series.Count;
                        for (var seriesIndex = 0; seriesIndex < series.Count; seriesIndex++)
                        {
                            var brush = new SolidColorBrush(palette[seriesIndex % palette.Length]);
                            var values = series[seriesIndex].Values.Take(labels.Count).ToArray();
                            for (var index = 0; index < values.Length; index++)
                            {
                                var x = plot.Left + slot * index + (slot - groupWidth) / 2 + barWidth * seriesIndex;
                                var rect = new Rect(x + 3, Math.Min(Y(0), Y(values[index])), Math.Max(1, barWidth - 6), Math.Abs(Y(values[index]) - Y(0)));
                                context.DrawRoundedRectangle(brush, null, rect, Math.Min(8, rect.Width / 2), Math.Min(8, rect.Height / 2));
                                if (series.Count == 1 && labels.Count <= 16)
                                {
                                    var label = Text(Short(values[index]), 22, ink);
                                    context.DrawText(label, new Point(rect.X + rect.Width / 2 - label.Width / 2, rect.Top - label.Height - 6));
                                }
                            }
                        }
                    }
                }
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            SavePng(bitmap, output);
            return true;
        }
        catch (Exception exception)
        {
            Log.Error("Chart failed", exception);
            return false;
        }
    }

    private static void SavePng(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    // MARK: Subject cut-out

    private static bool CutOut(string input, string output)
    {
        try
        {
            var cutout = PictureCutter.Cut(File.ReadAllBytes(input));
            if (cutout is null || cutout.IsWholePicture || cutout.Mask.Length == 0) { return false; }
            // The skin is flattened on white; rebuild see-through from the mask grid (bilinear, soft edges).
            var pixels = (byte[])cutout.Skin.Clone();
            for (var y = 0; y < cutout.SkinHeight; y++)
            {
                var gridY = (double)y / Math.Max(1, cutout.SkinHeight - 1) * (cutout.GridHeight - 1);
                var y0 = (int)gridY; var y1 = Math.Min(y0 + 1, cutout.GridHeight - 1); var fy = gridY - y0;
                for (var x = 0; x < cutout.SkinWidth; x++)
                {
                    var gridX = (double)x / Math.Max(1, cutout.SkinWidth - 1) * (cutout.GridWidth - 1);
                    var x0 = (int)gridX; var x1 = Math.Min(x0 + 1, cutout.GridWidth - 1); var fx = gridX - x0;
                    double Sample(int sx, int sy) => cutout.Mask[sy * cutout.GridWidth + sx] > 0 ? 1.0 : 0.0; // grid cells are 0 or 1
                    var alpha = (Sample(x0, y0) * (1 - fx) + Sample(x1, y0) * fx) * (1 - fy) + (Sample(x0, y1) * (1 - fx) + Sample(x1, y1) * fx) * fy;
                    alpha = Math.Clamp((alpha - 0.35) / 0.3, 0, 1);
                    var index = (y * cutout.SkinWidth + x) * 4;
                    pixels[index] = (byte)(pixels[index] * alpha);
                    pixels[index + 1] = (byte)(pixels[index + 1] * alpha);
                    pixels[index + 2] = (byte)(pixels[index + 2] * alpha);
                    pixels[index + 3] = (byte)(alpha * 255);
                }
            }
            SavePng(BitmapSource.Create(cutout.SkinWidth, cutout.SkinHeight, 96, 96, PixelFormats.Pbgra32, null, pixels, cutout.SkinWidth * 4), output);
            return true;
        }
        catch (Exception exception)
        {
            Log.Error("Cut-out failed", exception);
            return false;
        }
    }

    // MARK: PDF (WPF layout → page pictures → PDF)

    private static void WritePdf(string markdown, string title, string output)
    {
        const double pageWidth = 794, pageHeight = 1123; // A4 at 96 dpi
        var document = new FlowDocument
        {
            PageWidth = pageWidth, PageHeight = pageHeight, PagePadding = new Thickness(72, 80, 72, 80), ColumnWidth = double.PositiveInfinity,
            FontFamily = new FontFamily("Segoe UI, Tahoma"), FontSize = 15, Foreground = new SolidColorBrush(Color.FromRgb(26, 26, 31)),
        };
        Paragraph Para(string text, double size = 15, bool bold = false, Color? color = null, double after = 8)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, after), FontSize = size, FlowDirection = OfficeWriter.IsRightToLeft(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            if (color is { } value) { paragraph.Foreground = new SolidColorBrush(value); }
            foreach (var (part, isBold) in OfficeWriter.BoldRuns(text)) { paragraph.Inlines.Add(new Run(part) { FontWeight = bold || isBold ? FontWeights.Bold : FontWeights.Normal }); }
            return paragraph;
        }
        if (title.Length > 0) { document.Blocks.Add(Para(title, 30, bold: true, after: 18)); }
        List? list = null;
        foreach (var block in OfficeWriter.Blocks(markdown))
        {
            if (block is not (OfficeWriter.Bullet or OfficeWriter.Numbered)) { list = null; }
            switch (block)
            {
                case OfficeWriter.Heading heading:
                    document.Blocks.Add(Para(heading.Text, heading.Level <= 1 ? 22 : heading.Level == 2 ? 18 : 16, bold: true, color: heading.Level <= 1 ? Color.FromRgb(31, 79, 184) : null, after: 6));
                    break;
                case OfficeWriter.Bullet or OfficeWriter.Numbered:
                    if (list is null)
                    {
                        list = new List { MarkerStyle = block is OfficeWriter.Numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 8) };
                        document.Blocks.Add(list);
                    }
                    list.ListItems.Add(new ListItem(Para(block is OfficeWriter.Bullet bullet ? bullet.Text : ((OfficeWriter.Numbered)block).Text, after: 2)));
                    break;
                case OfficeWriter.Paragraph paragraph: document.Blocks.Add(Para(paragraph.Text)); break;
                case OfficeWriter.Rule: document.Blocks.Add(new BlockUIContainer(new System.Windows.Controls.Separator())); break;
                case OfficeWriter.Table table:
                {
                    var wpfTable = new Table { CellSpacing = 0, Margin = new Thickness(0, 6, 0, 12), BorderBrush = new SolidColorBrush(Color.FromRgb(214, 216, 222)), BorderThickness = new Thickness(1) };
                    var columns = table.Rows.Max(row => row.Count);
                    for (var column = 0; column < columns; column++) { wpfTable.Columns.Add(new TableColumn()); }
                    var group = new TableRowGroup();
                    for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
                    {
                        var row = new TableRow();
                        if (rowIndex == 0) { row.Background = new SolidColorBrush(Color.FromRgb(238, 242, 251)); }
                        for (var column = 0; column < columns; column++)
                        {
                            var text = column < table.Rows[rowIndex].Count ? table.Rows[rowIndex][column] : "";
                            row.Cells.Add(new TableCell(Para(text, 14, bold: rowIndex == 0, after: 0)) { Padding = new Thickness(8, 5, 8, 5), BorderBrush = new SolidColorBrush(Color.FromRgb(214, 216, 222)), BorderThickness = new Thickness(0.5) });
                        }
                        group.Rows.Add(row);
                    }
                    wpfTable.RowGroups.Add(group);
                    document.Blocks.Add(wpfTable);
                    break;
                }
            }
        }

        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
        paginator.PageSize = new Size(pageWidth, pageHeight);
        paginator.ComputePageCount();
        var pages = new List<(byte[] Jpeg, int Width, int Height)>();
        for (var index = 0; index < paginator.PageCount && index < 200; index++)
        {
            var page = paginator.GetPage(index);
            var container = new ContainerVisual();
            var background = new DrawingVisual();
            using (var context = background.RenderOpen()) { context.DrawRectangle(Brushes.White, null, new Rect(0, 0, pageWidth, pageHeight)); }
            container.Children.Add(background);
            container.Children.Add(page.Visual);
            var bitmap = new RenderTargetBitmap((int)(pageWidth * 2), (int)(pageHeight * 2), 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(container);
            var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            pages.Add((stream.ToArray(), bitmap.PixelWidth, bitmap.PixelHeight));
        }
        WriteImagePdf(pages, output, 595, 842);
    }

    /// <summary>A minimal PDF: one JPEG per A4 page.</summary>
    private static void WriteImagePdf(List<(byte[] Jpeg, int Width, int Height)> pages, string output, double pointWidth, double pointHeight)
    {
        using var stream = File.Create(output);
        var offsets = new List<long>();
        void Write(string text) { var bytes = Encoding.ASCII.GetBytes(text); stream.Write(bytes, 0, bytes.Length); }
        void Begin(int number) { offsets.Add(stream.Position); Write($"{number} 0 obj\n"); }
        Write("%PDF-1.4\n%âãÏÓ\n");
        var pageCount = pages.Count;
        // 1 catalog, 2 pages, then 3 objects per page: page, image, content
        Begin(1); Write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Begin(2); Write($"<< /Type /Pages /Count {pageCount} /Kids [{string.Join(" ", Enumerable.Range(0, pageCount).Select(index => $"{3 + index * 3} 0 R"))}] >>\nendobj\n");
        var size = $"{pointWidth.ToString(CultureInfo.InvariantCulture)} {pointHeight.ToString(CultureInfo.InvariantCulture)}";
        for (var index = 0; index < pageCount; index++)
        {
            int pageObject = 3 + index * 3, imageObject = pageObject + 1, contentObject = pageObject + 2;
            Begin(pageObject);
            Write($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {size}] /Resources << /XObject << /Im{index} {imageObject} 0 R >> >> /Contents {contentObject} 0 R >>\nendobj\n");
            Begin(imageObject);
            Write($"<< /Type /XObject /Subtype /Image /Width {pages[index].Width} /Height {pages[index].Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {pages[index].Jpeg.Length} >>\nstream\n");
            stream.Write(pages[index].Jpeg, 0, pages[index].Jpeg.Length);
            Write("\nendstream\nendobj\n");
            var content = $"q {size.Split(' ')[0]} 0 0 {size.Split(' ')[1]} 0 0 cm /Im{index} Do Q";
            Begin(contentObject);
            Write($"<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n");
        }
        var xref = stream.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) { Write($"{offset:D10} 00000 n \n"); }
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}
