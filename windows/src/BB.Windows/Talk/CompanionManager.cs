using System.Windows;
using System.Windows.Threading;
using BB.Agents;
using BB.AI;
using BB.Chat;
using BB.Sketching;
using BB.Infra;
using BB.Jobs;
using BB.Pointing;
using BB.Speech;
using BB.Windows.Native;
using BB.Windows.Overlays;
using BB.Windows.Services;
using BB.Writing;
using Drawing = System.Drawing;

namespace BB.Windows.Talk;

/// <summary>A screen capture plus its on-device text reading.</summary>
public sealed record ReadScreen(ScreenShot Shot, string TextDescription);

/// <summary>
/// The central controller (Mac: CompanionManager). Owns the Talk / Dictate /
/// Write pipelines, the overlays and the voice state the windows show.
/// </summary>
public sealed class CompanionManager
{
    private readonly Dispatcher dispatcher;
    private readonly HotkeyRouter hotkeyRouter;
    private readonly MicrophoneRecorder microphone = new();
    private readonly PointerGestureTracker pointerGestureTracker = new();
    private readonly AnnotationOverlay annotationOverlay = new();
    private readonly FocusRegionSelection focusRegionSelection = new();
    public CursorBuddyWindow CursorBuddy { get; } = new();
    public StatusIsland StatusIsland { get; } = new();
    /// <summary>Real-time graphics: Brains sketches what it's explaining on this card.</summary>
    private readonly WhiteboardCard whiteboard = new();
    private readonly DocumentDropWindow documentDrop = new();
    private CancellationTokenSource? sketchCancellation;
    private string? lastSketchSummary;
    private readonly HashSet<WhiteboardRow> picturesBeingDrawn = new();

    private ConversationStore Conversations => ConversationStore.Shared;
    private SpeechOutputEngine Speech => SpeechOutputEngine.Shared;

    public BuddyVoiceState VoiceState { get; private set; } = BuddyVoiceState.Idle;
    public VoiceMode? ActiveVoiceMode { get; private set; }
    public string? StatusMessage { get; private set; }
    public Drawing.Rectangle? FocusRegion { get; private set; }
    public bool IsClickToTalkActive { get; private set; }
    /// <summary>The sentence BB is saying right now (captions).</summary>
    public string? CurrentCaption { get; private set; }

    /// <summary>The island / a notification wants the main window: "chat", "settings" or "job" (+ job id, null = new job).</summary>
    public event Action<string, Guid?>? OpenMainWindowRequested;
    public double AudioLevel { get; private set; }

    /// <summary>Raised on the UI thread whenever anything the windows show changes.</summary>
    public event Action? Changed;
    /// <summary>The main window hides while the user drags a focus area.</summary>
    public event Action<bool>? MainWindowHiddenForSelection;

    private CancellationTokenSource? currentResponseCancellation;
    private CancellationTokenSource? statusMessageCancellation;
    private CancellationTokenSource? annotationClearCancellation;
    private Task<List<ReadScreen>>? pendingScreenCapture;
    private PointerGesture? pendingPointerGesture;
    private ForegroundAppContext? voiceSessionAppContext;
    private bool isRecording;

    public CompanionManager(Dispatcher dispatcher, HotkeyRouter hotkeyRouter)
    {
        this.dispatcher = dispatcher;
        this.hotkeyRouter = hotkeyRouter;
        hotkeyRouter.Pressed += BeginVoiceSession;
        hotkeyRouter.Released += EndVoiceSession;
        hotkeyRouter.Cancelled += CancelVoiceSession;
        hotkeyRouter.EscapePressed += () =>
        {
            StopCurrentResponse();
            ClearAnnotations();
        };
        hotkeyRouter.FocusAreaPressed += () =>
        {
            if (FocusRegion is not null) { ClearFocusRegion(); } else { BeginFocusRegionSelection(); }
        };
        microphone.LevelChanged += level => dispatcher.BeginInvoke(() =>
        {
            AudioLevel = level;
            CursorBuddy.SetAudioLevel(level);
            StatusIsland.SetAudioLevel(level);
            AudioLevelChanged?.Invoke(level);
        });
        Speech.FirstAudioStarted += () => dispatcher.BeginInvoke(() =>
        {
            if (currentResponseCancellation is { IsCancellationRequested: false }) { SetVoiceState(BuddyVoiceState.Responding); }
        });
        StatusIsland.StopRequested = StopCurrentResponse;
        SpeechOutputEngine.VoiceNotice += notice => dispatcher.BeginInvoke(() =>
        {
            if (StatusMessage != notice) { ShowStatusMessage(notice); }
        });
        CursorBuddy.IsEnabledByUser = IsCursorEnabled;

        Speech.CaptionChanged += (caption, seconds) => dispatcher.BeginInvoke(() =>
        {
            if (!VoicePreferences.ShowsCaptions && CurrentCaption is null) { return; }
            ShowCaption(caption, seconds);
        });
        StatusIsland.TalkRequested = ToggleClickToTalk;
        StatusIsland.ChatRequested = () => OpenMainWindowRequested?.Invoke("chat", null);
        StatusIsland.SettingsRequested = () => OpenMainWindowRequested?.Invoke("settings", null);
        StatusIsland.JobRequested = jobId => OpenMainWindowRequested?.Invoke("job", jobId);
        // Drop a file at the top of the screen, and the coding brain for code questions.
        documentDrop.ShowJob = jobId => OpenMainWindowRequested?.Invoke("job", jobId);
        documentDrop.Start();
        DocumentKit.ImageTextReader = path =>
        {
            using var image = new System.Drawing.Bitmap(path);
            return ScreenTextReader.Describe(image, System.IO.Path.GetFileName(path));
        };
        CodingBrain.KeyProvider = () => KeyStore.Shared.Value(ApiKeyKind.OpenRouter);
        _ = Task.Run(CodingBrain.RefreshIfNeededAsync);
        JobStore.Shared.Changed += () => dispatcher.BeginInvoke(RefreshIslandIfIdle);
        // Exams: PDF pages are read with their pictures; the sheet's math library ships with the app.
        ExamSolver.PageReader = ExamPages.Read;
        ExamSolver.KatexFolder = System.IO.Path.Combine(AppContext.BaseDirectory, "katex");
        // 3D models from pictures get their real shape from the on-device depth model.
        ObjectCutout.DepthProvider = DepthEstimator.Nearness;
        JobRunner.Shared.ApiKeyProvider = async () =>
        {
            var unlocked = await dispatcher.InvokeAsync(() => KeyStore.Shared.UnlockIfNeededAsync(MainWindowHandle())).Task.Unwrap();
            return unlocked ? KeyStore.Shared.Value(ApiKeyKind.Zai) : null;
        };
        JobRunner.Shared.JobFinished += job => dispatcher.BeginInvoke(() => AnnounceFinishedJob(job));
        // The agent's hands: sandboxed code, media, charts, PDFs, files, approvals.
        AgentPowerHost.Install(dispatcher);
        AgentTools.OpenLinkHandler = url => dispatcher.BeginInvoke(() =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception exception) { Log.Error("Couldn't open link", exception); }
        });
    }

    /// <summary>Raised when a job finishes, for the tray balloon.</summary>
    public event Action<Job>? JobFinished;

    private void RefreshIslandIfIdle()
    {
        if (VoiceState == BuddyVoiceState.Idle) { RefreshIsland(); }
        Changed?.Invoke();
    }

    public event Action<double>? AudioLevelChanged;

    public bool IsCursorEnabled
    {
        get => Settings.Shared.GetBool("isBuddyCursorEnabled", true);
        set
        {
            Settings.Shared.Set("isBuddyCursorEnabled", value);
            CursorBuddy.IsEnabledByUser = value;
            CursorBuddy.UpdateVisibility();
            Changed?.Invoke();
        }
    }

    public void Start()
    {
        WhisperEngine.Shared.RefreshState();
        CursorBuddy.UpdateVisibility();
        RefreshIsland();
    }

    private void SetVoiceState(BuddyVoiceState state)
    {
        VoiceState = state;
        CursorBuddy.SetVoiceState(state);
        RefreshIsland();
        Changed?.Invoke();
    }

    private void RefreshIsland()
    {
        if (VoiceState == BuddyVoiceState.Listening)
        {
            var mode = ActiveVoiceMode ?? VoiceMode.Talk;
            var (title, keys) = mode switch
            {
                VoiceMode.Dictate => ("Dictating", "R-Ctrl"),
                VoiceMode.Write => ("What should I write?", "Alt+Win"),
                _ => ("Listening", "Ctrl+Win"),
            };
            StatusIsland.Update(StatusIsland.IslandContent.Listening, title, keys);
        }
        else if (VoiceState == BuddyVoiceState.Processing)
        {
            StatusIsland.Update(StatusIsland.IslandContent.Working, ActiveVoiceMode == VoiceMode.Dictate ? "Typing…" : "Thinking…");
        }
        else if (VoiceState == BuddyVoiceState.Responding)
        {
            if (VoicePreferences.ShowsCaptions && CurrentCaption is { Length: > 0 } caption)
            {
                StatusIsland.Update(StatusIsland.IslandContent.Caption, caption);
            }
            else
            {
                StatusIsland.Update(StatusIsland.IslandContent.Speaking, "Speaking");
            }
        }
        else if (StatusMessage is { } message)
        {
            StatusIsland.Update(StatusIsland.IslandContent.Status, message);
        }
        else if (VoicePreferences.ShowsCaptions && CurrentCaption is { Length: > 0 } caption && Speech.IsPlaying)
        {
            StatusIsland.Update(StatusIsland.IslandContent.Caption, caption);
        }
        else if (JobStore.Shared.ActiveJobs is { Count: > 0 } activeJobs)
        {
            var firstJob = activeJobs[0];
            var step = firstJob.Steps.LastOrDefault(candidate => candidate.Kind == JobStepKind.Tool)?.Text ?? "Starting…";
            var title = activeJobs.Count > 1 ? $"{firstJob.Title}  +{activeJobs.Count - 1}" : firstJob.Title;
            StatusIsland.Update(StatusIsland.IslandContent.Job, title, subText: step);
        }
        else
        {
            StatusIsland.Update(StatusIsland.IslandContent.Hidden, "");
        }
    }

    /// <summary>A short message in the status pill for a few seconds.</summary>
    public void ShowStatusMessage(string message)
    {
        StatusMessage = message;
        statusMessageCancellation?.Cancel();
        var cancellation = statusMessageCancellation = new CancellationTokenSource();
        RefreshIsland();
        Changed?.Invoke();
        _ = Task.Delay(3500, cancellation.Token).ContinueWith(task =>
        {
            if (task.IsCanceled) { return; }
            dispatcher.BeginInvoke(() =>
            {
                StatusMessage = null;
                RefreshIsland();
                Changed?.Invoke();
            });
        }, TaskScheduler.Default);
    }

    // ——— Voice sessions ———

    private void BeginVoiceSession(VoiceMode mode)
    {
        if (isRecording) { return; }
        // Warm up the on-demand engines while the user is still speaking.
        WhisperEngine.Shared.EnsureServerRunning();
        if (mode == VoiceMode.Talk) { LocalVoiceEngine.Shared.Preload(); }
        ActiveVoiceMode = mode;
        voiceSessionAppContext = mode == VoiceMode.Talk ? null : TextInsertionService.CurrentForegroundApp();
        if (mode == VoiceMode.Talk)
        {
            ClearAnnotations();
            pendingPointerGesture = null;
            pointerGestureTracker.BeginTracking();
        }

        currentResponseCancellation?.Cancel();
        Speech.StopPlayback();
        CursorBuddy.ClearPoint();

        try
        {
            microphone.Start();
            isRecording = true;
            SetVoiceState(BuddyVoiceState.Listening);
        }
        catch
        {
            ActiveVoiceMode = null;
            IsClickToTalkActive = false;
            hotkeyRouter.ResetActiveMode();
            pointerGestureTracker.ClearTrail();
            SetVoiceState(BuddyVoiceState.Idle);
            ShowStatusMessage("Brains can't use the microphone — check Windows privacy settings");
        }
    }

    private void EndVoiceSession(VoiceMode mode)
    {
        if (!isRecording) { return; }
        isRecording = false;
        IsClickToTalkActive = false;
        if (mode == VoiceMode.Talk)
        {
            pendingPointerGesture = pointerGestureTracker.EndTracking();
            if (pendingPointerGesture is PointerGesture.CircledArea circled)
            {
                Log.Info($"⭕️ Circled area {circled.Area.Width}×{circled.Area.Height}");
            }
            else
            {
                pointerGestureTracker.ClearTrail();
            }
        }
        // Dictation never needs the screen; Talk and Write capture it now, in parallel with transcription.
        if (mode != VoiceMode.Dictate) { StartScreenCaptureInBackground(); }

        var pcmAudio = microphone.Stop();
        SetVoiceState(BuddyVoiceState.Processing);
        _ = TranscribeAndRouteAsync(pcmAudio, mode);
    }

    private async Task TranscribeAndRouteAsync(byte[] pcmAudio, VoiceMode mode)
    {
        string transcript;
        try
        {
            transcript = await WhisperEngine.Shared.TranscribeAsync(pcmAudio, CancellationToken.None);
        }
        catch (Exception exception)
        {
            Log.Error("Transcription failed", exception);
            ActiveVoiceMode = null;
            SetVoiceState(BuddyVoiceState.Idle);
            pointerGestureTracker.ClearTrail();
            ShowStatusMessage(WhisperEngine.Shared.State == EngineState.ModelMissing
                ? "Enable listening first — open Brains to download the speech engine"
                : "Brains couldn't hear that — try again");
            return;
        }

        var trimmedTranscript = transcript.Trim();
        switch (mode)
        {
            case VoiceMode.Talk:
                ActiveVoiceMode = null;
                if (trimmedTranscript.Length == 0 && pendingPointerGesture is PointerGesture.CircledArea)
                {
                    // Circling something without saying anything still gets an answer.
                    Log.Info("⭕️ Circle without words — explaining the circled area");
                    RespondToUserMessage(PromptLibrary.SilentCircleQuestion, isVoice: true);
                }
                else if (trimmedTranscript.Length == 0)
                {
                    pendingScreenCapture = null;
                    pointerGestureTracker.ClearTrail();
                    SetVoiceState(BuddyVoiceState.Idle);
                    ShowStatusMessage("Didn't catch that");
                }
                // A whole exam is long careful work: it always runs as a job with an answer sheet.
                else if ((JobRunner.SpokenJobRequest(trimmedTranscript) ?? (ExamSolver.IsWholeExamRequest(trimmedTranscript) ? trimmedTranscript : null)) is { } jobRequest)
                {
                    StartJobFromVoice(jobRequest, trimmedTranscript);
                }
                else
                {
                    RespondToUserMessage(trimmedTranscript, isVoice: true);
                }
                break;
            case VoiceMode.Dictate:
                await InsertDictatedTextAsync(trimmedTranscript);
                break;
            case VoiceMode.Write:
                await WriteWithScreenAsync(trimmedTranscript);
                break;
        }
    }

    private void CancelVoiceSession(bool silently)
    {
        pointerGestureTracker.ClearTrail();
        pendingPointerGesture = null;
        if (isRecording)
        {
            isRecording = false;
            microphone.Stop();
        }
        ActiveVoiceMode = null;
        IsClickToTalkActive = false;
        pendingScreenCapture = null;
        hotkeyRouter.ResetActiveMode();
        SetVoiceState(BuddyVoiceState.Idle);
        if (!silently) { ShowStatusMessage("Cancelled"); }
    }

    /// <summary>The mic pill in the main window: click once to start talking, again to send.</summary>
    public void ToggleClickToTalk()
    {
        if (IsClickToTalkActive)
        {
            EndVoiceSession(VoiceMode.Talk);
        }
        else
        {
            IsClickToTalkActive = true;
            BeginVoiceSession(VoiceMode.Talk);
        }
        Changed?.Invoke();
    }

    /// <summary>Stops whatever BB is saying or doing right now (Stop button / Esc).</summary>
    public void StopCurrentResponse()
    {
        DismissSketch();
        var wasBusy = VoiceState is BuddyVoiceState.Processing or BuddyVoiceState.Responding || Speech.IsPlaying;
        currentResponseCancellation?.Cancel();
        currentResponseCancellation = null;
        Speech.StopPlayback();
        CursorBuddy.ClearPoint();
        pointerGestureTracker.ClearTrail();
        SetVoiceState(BuddyVoiceState.Idle);
        if (wasBusy)
        {
            Log.Info("⏹ Stopped by user");
            ShowStatusMessage("Stopped");
        }
    }

    // ——— Dictate ———

    private async Task InsertDictatedTextAsync(string transcript)
    {
        ActiveVoiceMode = null;
        SetVoiceState(BuddyVoiceState.Idle);
        if (transcript.Length == 0)
        {
            ShowStatusMessage("Didn't catch that");
            return;
        }
        var (outcome, applicationName) = await TextInsertionService.InsertAsync(transcript, voiceSessionAppContext);
        ShowStatusMessage(TextInsertionService.StatusText(outcome, applicationName));
    }

    // ——— Write with screen ———

    private async Task WriteWithScreenAsync(string instruction)
    {
        ActiveVoiceMode = null;
        if (instruction.Length == 0)
        {
            pendingScreenCapture = null;
            SetVoiceState(BuddyVoiceState.Idle);
            ShowStatusMessage("Didn't catch that");
            return;
        }
        var appContext = voiceSessionAppContext;
        var screenCapture = pendingScreenCapture ?? CaptureAndReadAsync(FocusRegion);
        pendingScreenCapture = null;
        currentResponseCancellation?.Cancel();
        var cancellation = currentResponseCancellation = new CancellationTokenSource();
        SetVoiceState(BuddyVoiceState.Processing);
        if (!await KeyStore.Shared.UnlockIfNeededAsync(MainWindowHandle()))
        {
            SetVoiceState(BuddyVoiceState.Idle);
            ShowStatusMessage("Brains is locked — unlock with Windows Hello");
            return;
        }
        try
        {
            var screens = await screenCapture;
            var images = screens.Select(screen => new ScreenImage(screen.Shot.JpegData,
                $"{screen.Shot.Label} (image dimensions: {screen.Shot.ScreenshotWidth}x{screen.Shot.ScreenshotHeight} pixels)", screen.TextDescription)).ToList();
            var fullText = await ModelRace.RunAsync(() => KeyStore.Shared.Value(ApiKeyKind.Zai), images,
                ScreenWriter.SystemPrompt(appContext), Array.Empty<(string, string)>(), ScreenWriter.UserPrompt(instruction, appContext), _ => { }, cancellation.Token);
            if (cancellation.IsCancellationRequested) { return; }
            var writtenText = ScreenWriter.CleanedModelOutput(fullText);
            SetVoiceState(BuddyVoiceState.Idle);
            var (outcome, applicationName) = await TextInsertionService.InsertAsync(writtenText, appContext);
            ShowStatusMessage(TextInsertionService.StatusText(outcome, applicationName));
            Conversations.AppendMessage(ChatRole.User, "✍️ " + instruction, isVoice: true);
            Conversations.AppendMessage(ChatRole.Assistant, writtenText, isVoice: false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (cancellation.IsCancellationRequested) { return; }
            SetVoiceState(BuddyVoiceState.Idle);
            ShowStatusMessage(ModelRace.FriendlyErrorMessage(exception));
        }
    }

    // ——— Captions ———

    private CancellationTokenSource? captionCancellation;

    /// <summary>Shows the sentence being heard; a long one is shown in parts timed to its audio.</summary>
    private void ShowCaption(string? caption, double seconds)
    {
        captionCancellation?.Cancel();
        if (caption is null)
        {
            CurrentCaption = null;
            RefreshIsland();
            return;
        }
        var parts = CaptionParts(StreamingSentenceSplitter.SpeakableText(caption, isFinal: true).Trim());
        if (parts.Count <= 1 || seconds <= 0)
        {
            CurrentCaption = parts.FirstOrDefault();
            RefreshIsland();
            return;
        }
        var cancellation = captionCancellation = new CancellationTokenSource();
        var total = (double)parts.Sum(part => part.Length);
        _ = dispatcher.InvokeAsync(async () =>
        {
            foreach (var part in parts)
            {
                if (cancellation.IsCancellationRequested) { return; }
                CurrentCaption = part;
                RefreshIsland();
                try { await Task.Delay(TimeSpan.FromSeconds(seconds * part.Length / total), cancellation.Token); }
                catch (OperationCanceledException) { return; }
            }
        });
    }

    /// <summary>Splits at spaces into pieces that fit the caption's two lines.</summary>
    public static List<string> CaptionParts(string text, int maximumLength = 96)
    {
        if (text.Length <= maximumLength) { return text.Length == 0 ? new() : new() { text }; }
        var parts = new List<string>();
        var current = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.Length + word.Length + 1 > maximumLength && current.Length > 0)
            {
                parts.Add(current);
                current = word;
            }
            else
            {
                current += (current.Length == 0 ? "" : " ") + word;
            }
        }
        if (current.Length > 0) { parts.Add(current); }
        return parts;
    }

    // ——— Screen labels ———

    private CancellationTokenSource? screenLabelCancellation;

    private static readonly System.Text.RegularExpressions.Regex screenMarksPattern = new(@"\b(label|mark|name the|circle)\b|برچسب|اسم.*(بذار|بنویس)|علامت|دور.*خط");

    /// <summary>A focused locate-only request, then the marks snap to real text on screen.</summary>
    private void StartScreenLabels(string question, List<ReadScreen> screens)
    {
        screenLabelCancellation?.Cancel();
        if (KeyStore.Shared.Value(ApiKeyKind.Zai) is not { } apiKey || screens.Count == 0) { return; }
        var cancellation = screenLabelCancellation = new CancellationTokenSource();
        var wantsRings = question.Contains("circle", StringComparison.OrdinalIgnoreCase) || question.Contains("دور");
        var screen = screens[0];
        _ = Task.Run(async () =>
        {
            try
            {
                var found = await SketchClient.LocateThingsAsync(apiKey, question, screen.Shot.JpegData, cancellation.Token);
                if (found.Count == 0 || cancellation.IsCancellationRequested) { return; }
                var tags = string.Concat(found.Select(item => wantsRings
                    ? $"[CIRCLE:{(int)item.X1},{(int)item.Y1},{(int)item.X2},{(int)item.Y2}:{item.Text}]"
                    : $"[LABEL:{(int)((item.X1 + item.X2) / 2)},{(int)((item.Y1 + item.Y2) / 2)}:{item.Text}]"));
                await dispatcher.InvokeAsync(() => ShowAnnotations(tags, new List<ReadScreen> { screen }, trustsAllMarks: true));
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { Log.Error("Screen labels failed", exception); }
        });
    }

    // ——— Real-time graphics ———

    /// <summary>Sketches the idea on the whiteboard card while Brains explains it out loud (Mac: RealtimeGraphics).</summary>
    private void StartSketch(string question, List<ReadScreen> screens, IReadOnlyList<(string UserText, string AssistantText)> history)
    {
        sketchCancellation?.Cancel();
        if (!SketchClient.IsEnabled || KeyStore.Shared.Value(ApiKeyKind.Zai) is not { } apiKey) { return; }
        // "hi" and "thanks" never need a picture, so don't even ask.
        if (question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < 3) { return; }
        var cancellation = sketchCancellation = new CancellationTokenSource();
        var screenText = string.Join("\n\n", screens.Select(screen => screen.TextDescription));
        var userMessage = SketchClient.UserMessage(question, screenText, whiteboard.IsShowing ? lastSketchSummary : null, history.Count > 0 ? history[^1].UserText : null, Conversations.ActiveAgent);
        picturesBeingDrawn.Clear();
        var parser = new WhiteboardStreamParser();
        var hasOpenedCard = false;
        var startTime = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            try
            {
                await SketchClient.StreamAsync(apiKey, userMessage, text => dispatcher.BeginInvoke(() =>
                {
                    if (cancellation.IsCancellationRequested) { return; }
                    parser.Update(BBPrivacy.Scrub(text));
                    if (parser.DeclinedToDraw)
                    {
                        if (whiteboard.IsShowing && lastSketchSummary is not null) { whiteboard.Close2(); }
                        return;
                    }
                    if (!hasOpenedCard && (parser.Title.Length > 0 || parser.Rows.Count > 0))
                    {
                        hasOpenedCard = true;
                        whiteboard.Open();
                        Log.Info($"✏️ Sketch started after {(DateTime.UtcNow - startTime).TotalSeconds:0.0}s");
                    }
                    if (hasOpenedCard)
                    {
                        whiteboard.Apply(parser);
                        ResolveRows(parser, question, cancellation.Token);
                    }
                }), cancellation.Token);
                await dispatcher.InvokeAsync(() =>
                {
                    if (hasOpenedCard && !cancellation.IsCancellationRequested)
                    {
                        lastSketchSummary = string.Join(", ", new[] { parser.Title }.Concat(parser.Rows.Select(row => row.Text.Length > 0 ? row.Text : string.Join(" ", row.Items)).Where(text => text.Length > 0)));
                        Log.Info($"✏️ Sketch finished: {parser.Rows.Count} rows in {(DateTime.UtcNow - startTime).TotalSeconds:0.0}s");
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { Log.Error("Sketch failed", exception); }
        });
    }

    /// <summary>Rows that need something real: a photo for a picture, a photo turned into a 3D model.</summary>
    private void ResolveRows(WhiteboardStreamParser parser, string question, CancellationToken cancellationToken)
    {
        foreach (var row in parser.Rows)
        {
            var needsPhoto = row.Kind == WhiteboardRowKind.Picture && row.Photo is null && !row.IsDrawingFailed && (row.WantsPhoto || row.Drawing is null);
            if (!needsPhoto && !row.IsBuildingModel || !picturesBeingDrawn.Add(row)) { continue; }
            var subjects = SketchClient.CheckedSubjects(new[] { row.PictureSubject }.Concat(row.PictureWords).ToList(), question);
            _ = Task.Run(async () =>
            {
                try
                {
                    var photo = await WikipediaImage.FetchAsync(subjects, cancellationToken);
                    WhiteboardModelSpec? spec = null;
                    if (row.IsBuildingModel && PictureCutter.Cut(photo) is { } cutout)
                    {
                        spec = WhiteboardModelSpec.FromPicture($"{subjects[0]}-{Guid.NewGuid()}", subjects[0], cutout);
                    }
                    _ = dispatcher.BeginInvoke(() =>
                    {
                        if (cancellationToken.IsCancellationRequested) { return; }
                        if (row.IsBuildingModel)
                        {
                            row.IsBuildingModel = false;
                            if (spec is not null) { row.ModelSpec = spec; }
                            else
                            {
                                // No photo: a flat picture of the same thing, never a guess.
                                row.Kind = WhiteboardRowKind.Picture;
                                row.Items = row.DiagramLabels;
                                row.Drawing = WhiteboardIcons.Drawing(subjects);
                                row.IsDrawingFailed = true;
                            }
                        }
                        else
                        {
                            row.Photo = photo;
                            row.IsDrawingFailed = photo is null;
                        }
                        whiteboard.RefreshRows();
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception exception) { Log.Error("Picture failed", exception); }
            }, cancellationToken);
        }
    }

    /// <summary>"Make this 3D": a model of what they circled or are looking at, from its real pixels.</summary>
    private void StartScreenModel(string question, ReadScreen screen, bool isWholeScreen, Drawing.Point? pointer)
    {
        sketchCancellation?.Cancel();
        var cancellation = sketchCancellation = new CancellationTokenSource();
        var isPersian = SpokenLanguageDetector.ContainsPersian(question);
        var window = isPersian ? "مدل سه‌بعدی" : "3d model";
        whiteboard.Open();
        whiteboard.SetWindowTitle(window);
        whiteboard.SetTitle(isPersian ? "در حال ساختن…" : "Building it in 3D…");
        var startTime = DateTime.UtcNow;
        var shot = screen.Shot;
        var apiKey = KeyStore.Shared.Value(ApiKeyKind.Zai);
        _ = Task.Run(async () =>
        {
            try
            {
                (double X, double Y)? point = null;
                if (isWholeScreen && pointer is { } at && shot.DisplayBounds.Contains(at))
                {
                    point = ((at.X - shot.DisplayBounds.Left) / (double)shot.DisplayBounds.Width, (at.Y - shot.DisplayBounds.Top) / (double)shot.DisplayBounds.Height);
                }
                var cutout = PictureCutter.Cut(shot.Image, point);
                // A whole screen is low detail: find the object, then look again up close.
                if (isWholeScreen && cutout is { IsWholePicture: false })
                {
                    var bounds = cutout.BoundsInSource;
                    var area = new Drawing.Rectangle(shot.DisplayBounds.Left + (int)(bounds.X * shot.DisplayBounds.Width), shot.DisplayBounds.Top + (int)(bounds.Y * shot.DisplayBounds.Height),
                        (int)(bounds.Width * shot.DisplayBounds.Width), (int)(bounds.Height * shot.DisplayBounds.Height));
                    area.Inflate(area.Width * 3 / 100, area.Height * 3 / 100);
                    area.Intersect(shot.DisplayBounds);
                    if (ScreenCapture.CaptureAll(area).FirstOrDefault() is { } sharper) { cutout = PictureCutter.Cut(sharper.Image, null) ?? cutout; }
                }
                if (cancellation.IsCancellationRequested) { return; }
                if (cutout is null)
                {
                    _ = dispatcher.BeginInvoke(() => whiteboard.Close2());
                    return;
                }
                var spec = WhiteboardModelSpec.FromPicture($"screen-{Guid.NewGuid()}", window, cutout);
                _ = dispatcher.BeginInvoke(() =>
                {
                    if (cancellation.IsCancellationRequested) { return; }
                    whiteboard.ShowModel(WhiteboardRow.ForModel(spec), window, isPersian ? "نسخه سه‌بعدی" : "Your object in 3D");
                    lastSketchSummary = window;
                    Log.Info($"🧊 3D model ready after {(DateTime.UtcNow - startTime).TotalSeconds:0.0}s");
                });
                if (apiKey is not null && await SketchClient.NameObjectAsync(apiKey, PictureCutter.Jpeg(cutout), isPersian, cancellation.Token) is { } name)
                {
                    _ = dispatcher.BeginInvoke(() =>
                    {
                        if (!cancellation.IsCancellationRequested) { whiteboard.SetTitle(name); }
                    });
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { Log.Error("3D model failed", exception); }
        });
    }

    private void DismissSketch()
    {
        sketchCancellation?.Cancel();
        sketchCancellation = null;
        screenLabelCancellation?.Cancel();
        whiteboard.Close2();
        lastSketchSummary = null;
    }

    // ——— Jobs (agent) ———

    /// <summary>"BB agent, …" by voice: start a job with what's on screen, and say so briefly.</summary>
    private void StartJobFromVoice(string jobRequest, string originalTranscript)
    {
        var screenCapture = pendingScreenCapture;
        pendingScreenCapture = null;
        pointerGestureTracker.ClearTrail();
        var agent = Conversations.ActiveAgent;
        var isPersian = SpokenLanguageDetector.ContainsPersian(originalTranscript);
        SetVoiceState(BuddyVoiceState.Idle);
        Speech.SpeakText(isPersian ? "حله، روش کار می‌کنم و خبرت می‌کنم." : "on it. i'll let you know when it's done.");
        ShowStatusMessage((isPersian ? "شروع شد: " : "Job started: ") + JobStore.MakeTitle(jobRequest));
        _ = Task.Run(async () =>
        {
            string? screenContext = null;
            var files = new List<string>();
            if (screenCapture is not null)
            {
                try
                {
                    var screens = await screenCapture;
                    screenContext = string.Join("\n\n", screens.Select(screen => screen.TextDescription));
                    // An exam on screen: the solver reads the screenshots themselves.
                    if (ExamSolver.LooksLikeExamRequest(jobRequest + " " + originalTranscript)) { files = SaveScreenshots(screens); }
                }
                catch (Exception exception) { Log.Error("Screen reading for job failed", exception); }
            }
            JobRunner.Shared.StartJob(jobRequest, agent, screenContext, files, startedByVoice: true);
        });
    }

    /// <summary>The screenshots as files, for a job that needs to look at them (an exam on screen).</summary>
    private static List<string> SaveScreenshots(IEnumerable<ReadScreen> screens)
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BB-screens-" + Guid.NewGuid());
        System.IO.Directory.CreateDirectory(folder);
        return screens.Select((screen, index) =>
        {
            var path = System.IO.Path.Combine(folder, $"screen {index + 1}.jpg");
            System.IO.File.WriteAllBytes(path, screen.Shot.JpegData);
            return path;
        }).ToList();
    }

    /// <summary>The [JOB:…] and [REMEMBER:…] tags at the end of a talk reply.</summary>
    private void HandleAgentTags(string responseText, bool isVoice, List<ReadScreen> screens)
    {
        foreach (var fact in JobRunner.RememberTags(responseText))
        {
            if (Memory.Remember(fact)) { Log.Info("🧠 Remembered a fact"); }
        }
        if (JobRunner.JobTag(responseText) is not { } jobTask) { return; }
        var screenContext = string.Join("\n\n", screens.Select(screen => screen.TextDescription));
        var files = ExamSolver.LooksLikeExamRequest(jobTask) ? SaveScreenshots(screens) : new List<string>();
        JobRunner.Shared.StartJob(jobTask, Conversations.ActiveAgent, screenContext.Length > 0 ? screenContext : null, files, startedByVoice: isVoice);
    }

    /// <summary>A finished job: show it in the island, and say it if it was asked by voice.</summary>
    private void AnnounceFinishedJob(Job job)
    {
        var isPersian = SpokenLanguageDetector.ContainsPersian(job.Prompt);
        if (job.Status == JobStatus.Done)
        {
            ShowStatusMessage((isPersian ? "تموم شد: " : "Job done: ") + job.Title);
            if (job.StartedByVoice && VoiceState == BuddyVoiceState.Idle && !Speech.IsPlaying)
            {
                var fileNote = job.CreatedFiles.Count == 0 ? "" : (isPersian ? " فایلش رو هم برات ذخیره کردم." : " i saved the file for you too.");
                Speech.SpeakText((isPersian ? "کارت تموم شد. " : "your job's done. ") + FirstSpokenSentence(job.Result) + fileNote);
            }
        }
        else if (job.Status == JobStatus.Failed)
        {
            ShowStatusMessage((isPersian ? "کار انجام نشد: " : "Job failed: ") + job.Title);
        }
        JobFinished?.Invoke(job);
    }

    private static string FirstSpokenSentence(string markdown)
    {
        var plain = StreamingSentenceSplitter.SpeakableText(markdown, isFinal: true);
        plain = System.Text.RegularExpressions.Regex.Replace(plain, @"(?m)^#+\s*.*$", "");
        plain = System.Text.RegularExpressions.Regex.Replace(plain, @"\[([^\]]+)\]\([^)]+\)", "$1");
        plain = System.Text.RegularExpressions.Regex.Replace(plain, @"https?://\S+", "").Trim();
        var sentence = new StreamingSentenceSplitter().TakeCompletedSentences(plain, isFinal: true).FirstOrDefault() ?? plain;
        return sentence.Length > 220 ? sentence[..220] : sentence;
    }

    // ——— Talk / typed chat ———

    private void StartScreenCaptureInBackground() => pendingScreenCapture = CaptureAndReadAsync(FocusRegion);

    private static Task<List<ReadScreen>> CaptureAndReadAsync(Drawing.Rectangle? focusRegion) => Task.Run(async () =>
    {
        var shots = ScreenCapture.CaptureAll(focusRegion);
        var readings = await Task.WhenAll(shots.Select(shot => Task.Run(() => ScreenTextReader.Describe(shot.Image, shot.Label))));
        return shots.Select((shot, index) => new ReadScreen(shot, readings[index])).ToList();
    });

    /// <summary>Entry point for typed messages from the main window.</summary>
    public void SendTypedMessage(string text)
    {
        var trimmedText = text.Trim();
        if (trimmedText.Length == 0) { return; }
        pendingPointerGesture = null;
        StartScreenCaptureInBackground();
        RespondToUserMessage(trimmedText, isVoice: false);
    }

    private IntPtr MainWindowHandle()
    {
        var mainWindow = Application.Current.MainWindow;
        return mainWindow is null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle;
    }

    /// <summary>
    /// The full response pipeline shared by voice and typed input: screenshot
    /// (already in flight) → streaming answer → each finished sentence is
    /// spoken at once → the [POINT] tag (asked for at the START) makes the
    /// pointer fly before the speech even begins.
    /// </summary>
    private async void RespondToUserMessage(string userText, bool isVoice)
    {
        try { await RespondToUserMessageAsync(userText, isVoice); }
        catch (Exception exception)
        {
            // async void: an escaped exception would close BB.
            Log.Error("Response pipeline failed", exception);
            SetVoiceState(BuddyVoiceState.Idle);
        }
    }

    private async Task RespondToUserMessageAsync(string userText, bool isVoice)
    {
        currentResponseCancellation?.Cancel();
        Speech.StopPlayback();
        var trimmedUserText = userText.Trim();
        if (trimmedUserText.Length == 0)
        {
            SetVoiceState(BuddyVoiceState.Idle);
            return;
        }
        var pointerGesture = isVoice ? pendingPointerGesture : null;
        pendingPointerGesture = null;

        var respondingAgent = Conversations.ActiveAgent;
        var systemPrompt = PromptLibrary.ComposedSystemPrompt(respondingAgent, isVoice, PromptLibrary.BackgroundJobInstructions + Memory.PromptSection());
        var history = Conversations.RecentExchangesForModel();
        Conversations.AppendMessage(ChatRole.User, trimmedUserText, isVoice);
        var assistantMessageId = Conversations.AppendMessage(ChatRole.Assistant, "", isVoice);
        var screenCapture = pendingScreenCapture ?? CaptureAndReadAsync(FocusRegion);
        pendingScreenCapture = null;

        var cancellation = currentResponseCancellation = new CancellationTokenSource();
        SetVoiceState(BuddyVoiceState.Processing);

        if (!await KeyStore.Shared.UnlockIfNeededAsync(MainWindowHandle()))
        {
            SetVoiceState(BuddyVoiceState.Idle);
            Conversations.UpdateMessageText(assistantMessageId, "🔒 Brains is locked. Unlock with Windows Hello to use your API keys.");
            return;
        }

        try
        {
            var screens = await screenCapture;
            if (cancellation.IsCancellationRequested) { return; }
            // "Make this 3D": the thing they circled or are looking at.
            var wantsScreenModel = SketchClient.IsEnabled && SketchClient.AsksFor3D(trimmedUserText)
                && (pointerGesture is not null || FocusRegion is not null || SketchClient.PointsAtScreen(trimmedUserText));
            if (wantsScreenModel && (screens.FirstOrDefault(screen => screen.Shot.IsCursorScreen) ?? screens.FirstOrDefault()) is { } modelScreen)
            {
                Win32.GetCursorPos(out var cursor);
                StartScreenModel(trimmedUserText, modelScreen, pointerGesture is not PointerGesture.CircledArea && FocusRegion is null, new Drawing.Point(cursor.X, cursor.Y));
            }
            else if (isVoice) { StartSketch(trimmedUserText, screens, history); }
            var images = screens.Select(screen => new ScreenImage(screen.Shot.JpegData,
                $"{screen.Shot.Label} (image dimensions: {screen.Shot.ScreenshotWidth}x{screen.Shot.ScreenshotHeight} pixels)", screen.TextDescription)).ToList();
            // Tell the model the reply language outright: on-screen text often pulls it the wrong way.
            var replyNotes = SpokenLanguageDetector.ContainsPersian(trimmedUserText) ? "\n\n(reply in persian)" : "\n\n(reply in english)";
            if (BBPrivacy.IsProbing(trimmedUserText)) { replyNotes += BBPrivacy.ProbingNote; }
            if (wantsScreenModel) { replyNotes += " (a real 3d model of what they're pointing at is appearing on a card beside you, made by itself and they can rotate it. in one or two sentences, say what the object is and one interesting thing about it. don't describe how the model was made.)"; }
            if (screenMarksPattern.IsMatch(trimmedUserText.ToLowerInvariant()))
            {
                replyNotes += " (labels are being placed on the screen for you; don't add [LABEL] tags, just explain each thing)";
                StartScreenLabels(trimmedUserText, screens);
            }
            var prefersVision = pointerGesture is not null || wantsScreenModel || ModelRace.QuestionNeedsEyes(trimmedUserText);
            var userPrompt = trimmedUserText;
            if (pointerGesture is not null)
            {
                var (description, closeUp) = DescribePointerGesture(pointerGesture, screens);
                if (description.Length > 0) { userPrompt += "\n\n" + description; }
                if (closeUp is not null) { images.Add(closeUp); }
            }

            var splitter = new StreamingSentenceSplitter();
            var hasHandledPointTag = false;
            var lastChatRedraw = DateTime.MinValue;
            var lastChunkHandled = DateTime.MinValue;
            void HandleChunk(string accumulatedText)
            {
                // Words arrive far faster than anyone can see or hear: handle them
                // about 12 times a second, not per word.
                if ((DateTime.UtcNow - lastChunkHandled).TotalMilliseconds < 80) { return; }
                lastChunkHandled = DateTime.UtcNow;
                dispatcher.BeginInvoke(() =>
                {
                    if (cancellation.IsCancellationRequested) { return; }
                    // Fly to the target the moment the tag is complete.
                    if (!hasHandledPointTag && PointingTags.ContainsCompletePointTag(accumulatedText))
                    {
                        hasHandledPointTag = true;
                        HandlePointTag(accumulatedText, screens);
                    }
                    // Redraw the chat at most 5 times a second while the answer streams.
                    if ((DateTime.UtcNow - lastChatRedraw).TotalMilliseconds >= 200)
                    {
                        lastChatRedraw = DateTime.UtcNow;
                        Conversations.UpdateMessageText(assistantMessageId, StreamingSentenceSplitter.RemovingPointTags(accumulatedText, isFinal: false).Trim());
                    }
                    if (isVoice)
                    {
                        foreach (var sentence in splitter.TakeCompletedSentences(accumulatedText, isFinal: false)) { Speech.EnqueueSentence(sentence); }
                    }
                });
            }
            var isPersianQuestion = SpokenLanguageDetector.ContainsPersian(trimmedUserText);
            string Private(string text) => BBPrivacy.Guarded(text, systemPrompt, isPersianQuestion);
            var fullResponseText = Private(await ModelRace.RunAsync(() => KeyStore.Shared.Value(ApiKeyKind.Zai), images, systemPrompt, history, userPrompt + replyNotes, text => HandleChunk(Private(text)), cancellation.Token, prefersVision, Conversations.ActiveAgent == BBAgent.Engineer || CodingBrain.IsCodingQuestion(trimmedUserText)));
            // A reply with nothing to say (only tags, or empty): ask once more.
            if (PointingTags.ParsePoint(fullResponseText).SpokenText.Trim().Length == 0 && !cancellation.IsCancellationRequested)
            {
                Log.Info("🔁 Empty reply — asking again");
                fullResponseText = Private(await ModelRace.RunAsync(() => KeyStore.Shared.Value(ApiKeyKind.Zai), images, systemPrompt, history, userPrompt + replyNotes, text => HandleChunk(Private(text)), cancellation.Token));
            }

            await dispatcher.InvokeAsync(() => { }); // let queued chunks land first
            if (cancellation.IsCancellationRequested) { return; }
            var parseResult = PointingTags.ParsePoint(fullResponseText);
            if (!hasHandledPointTag) { HandlePointTag(fullResponseText, screens); }
            ShowAnnotations(fullResponseText, screens);
            HandleAgentTags(fullResponseText, isVoice, screens);
            var finalReplyText = parseResult.SpokenText.Trim();
            if (finalReplyText.Length == 0)
            {
                finalReplyText = SpokenLanguageDetector.ContainsPersian(trimmedUserText)
                    ? "ببخشید، جوابی نگرفتم. یه بار دیگه بپرس."
                    : "Sorry, I didn't get an answer for that. Please ask me again.";
                fullResponseText = finalReplyText;
            }
            Conversations.UpdateMessageText(assistantMessageId, finalReplyText);
            // A specialist that handed the question to another buddy shouldn't leave a sketch of it up.
            if (respondingAgent != BBAgent.BB && SketchClient.IsHandOff(finalReplyText, respondingAgent)) { DismissSketch(); }
            if (isVoice)
            {
                foreach (var sentence in splitter.TakeCompletedSentences(fullResponseText, isFinal: true)) { Speech.EnqueueSentence(sentence); }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            if (cancellation.IsCancellationRequested) { return; }
            Log.Error("Companion response error", exception);
            var message = ModelRace.FriendlyErrorMessage(exception);
            Conversations.UpdateMessageText(assistantMessageId, "⚠️ " + message);
            if (isVoice)
            {
                Speech.SpeakText(KeyStore.Shared.HasValue(ApiKeyKind.Zai)
                    ? "Hmm, I couldn't reach the AI right now. Check your internet connection and your Z.ai API key and balance in Brains' settings."
                    : "I need a key first. Open Brains' settings and paste one in.");
            }
        }

        // Stay "responding" until the queued sentences finish playing.
        while (!cancellation.IsCancellationRequested && Speech.IsPlaying)
        {
            await Task.Delay(120);
        }
        if (!cancellation.IsCancellationRequested)
        {
            CurrentCaption = null;
            SetVoiceState(BuddyVoiceState.Idle);
            ScheduleAnnotationClear();
            pointerGestureTracker.ClearTrail();
        }
    }

    /// <summary>Turns a circle / hover into words the model understands (0–1000 grid), plus a close-up.</summary>
    private static (string Description, ScreenImage? CloseUp) DescribePointerGesture(PointerGesture gesture, List<ReadScreen> screens)
    {
        ReadScreen? ScreenContaining(Drawing.Point point) =>
            screens.FirstOrDefault(screen => screen.Shot.DisplayBounds.Contains(point)) ?? screens.FirstOrDefault(screen => screen.Shot.IsCursorScreen);
        (int X, int Y) Normalized(Drawing.Point point, ReadScreen screen)
        {
            var bounds = screen.Shot.DisplayBounds;
            var x = (int)Math.Round((point.X - bounds.Left) / (double)bounds.Width * 1000);
            var y = (int)Math.Round((point.Y - bounds.Top) / (double)bounds.Height * 1000);
            return (Math.Clamp(x, 0, 1000), Math.Clamp(y, 0, 1000));
        }

        switch (gesture)
        {
            case PointerGesture.HoveredPoint hovered:
            {
                if (ScreenContaining(hovered.Point) is not { } screen) { return ("", null); }
                var (x, y) = Normalized(hovered.Point, screen);
                return ($"(the user's mouse pointer is at ({x},{y}) on the 0-1000 grid of {screen.Shot.Label}. if they say \"this\", \"here\", \"that\", \"این\" or \"اینجا\", they mean what's under the pointer.)", null);
            }
            case PointerGesture.CircledArea circled:
            {
                var center = new Drawing.Point(circled.Area.Left + circled.Area.Width / 2, circled.Area.Top + circled.Area.Height / 2);
                if (ScreenContaining(center) is not { } screen) { return ("", null); }
                var (left, top) = Normalized(new Drawing.Point(circled.Area.Left, circled.Area.Top), screen);
                var (right, bottom) = Normalized(new Drawing.Point(circled.Area.Right, circled.Area.Bottom), screen);
                var description = $"(the user just drew a circle with their mouse around an area of {screen.Shot.Label}: from ({left},{top}) to ({right},{bottom}) on the 0-1000 grid. they're asking about what's inside that circle — focus your answer on it, and say what it is. a close-up of the circled area is attached.)";
                var closeUpBytes = ScreenCapture.CroppedCloseUp(circled.Area, screen.Shot);
                ScreenImage? closeUp = null;
                if (closeUpBytes is not null)
                {
                    const string closeUpLabel = "close-up of the area the user circled (positions in this close-up are relative to the close-up, not the screen)";
                    using var closeUpImage = new Drawing.Bitmap(new MemoryStream(closeUpBytes));
                    closeUp = new ScreenImage(closeUpBytes, closeUpLabel, ScreenTextReader.Describe(closeUpImage, closeUpLabel));
                }
                return (description, closeUp);
            }
            default:
                return ("", null);
        }
    }

    /// <summary>The screen a tag refers to: "screenN" (1-based) or the cursor's screen.</summary>
    private static ReadScreen? TargetScreen(int? screenNumber, List<ReadScreen> screens)
    {
        if (screenNumber is { } number && number >= 1 && number <= screens.Count) { return screens[number - 1]; }
        return screens.FirstOrDefault(screen => screen.Shot.IsCursorScreen) ?? screens.FirstOrDefault();
    }

    /// <summary>0–1000 model coordinates → physical screen pixels.</summary>
    private static Drawing.Point ToScreenPoint(double modelX, double modelY, ReadScreen screen)
    {
        var bounds = screen.Shot.DisplayBounds;
        var x = Math.Clamp(modelX, 0, 1000) / 1000.0 * bounds.Width + bounds.Left;
        var y = Math.Clamp(modelY, 0, 1000) / 1000.0 * bounds.Height + bounds.Top;
        return new Drawing.Point((int)Math.Round(x), (int)Math.Round(y));
    }

    private void HandlePointTag(string responseText, List<ReadScreen> screens)
    {
        var parseResult = PointingTags.ParsePoint(responseText);
        if (!parseResult.HasCoordinate || TargetScreen(parseResult.ScreenNumber, screens) is not { } screen) { return; }
        // If the thing it named is text on screen, use that text's exact position.
        var match = PointingTags.MatchingTextItem(parseResult.ElementLabel, parseResult.X!.Value, parseResult.Y!.Value, PointingTags.ParseScreenText(screen.TextDescription));
        var target = match is null ? ToScreenPoint(parseResult.X!.Value, parseResult.Y!.Value, screen) : ToScreenPoint(match.CenterX, match.CenterY, screen);
        Log.Info($"🎯 Element pointing: ({target.X}, {target.Y}) → \"{parseResult.ElementLabel ?? "element"}\"");
        CursorBuddy.PointAt(target, parseResult.ElementLabel);
    }

    private void ShowAnnotations(string responseText, List<ReadScreen> screens, bool trustsAllMarks = false)
    {
        var annotations = new List<ScreenAnnotation>();
        // A model that only got the screen's text can't see pictures: a mark that
        // doesn't match real text on screen is a guess, so it's dropped.
        var canSeeScreen = trustsAllMarks || ModelRace.LastWinnerCouldSee;
        IReadOnlyList<ScreenTextItem> TextOn(ReadScreen screen) => PointingTags.ParseScreenText(screen.TextDescription);
        foreach (var box in PointingTags.ParseBoxes(responseText))
        {
            if (TargetScreen(box.ScreenNumber, screens) is not { } screen) { continue; }
            if (!canSeeScreen && PointingTags.MatchingTextItem(box.Label, (box.X1 + box.X2) / 2, (box.Y1 + box.Y2) / 2, TextOn(screen)) is null) { continue; }
            var first = ToScreenPoint(box.X1, box.Y1, screen);
            var second = ToScreenPoint(box.X2, box.Y2, screen);
            var area = Drawing.Rectangle.FromLTRB(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y), Math.Max(first.X, second.X), Math.Max(first.Y, second.Y));
            if (area.Width <= 4 || area.Height <= 4) { continue; }
            annotations.Add(new ScreenAnnotation.Highlight(area, box.Label));
        }
        foreach (var step in PointingTags.ParseSteps(responseText))
        {
            if (TargetScreen(step.ScreenNumber, screens) is not { } screen) { continue; }
            if (!canSeeScreen && PointingTags.MatchingTextItem(step.Label, step.X, step.Y, TextOn(screen)) is null) { continue; }
            annotations.Add(new ScreenAnnotation.Step(step.Number, ToScreenPoint(step.X, step.Y, screen), step.Label));
        }
        foreach (var circle in PointingTags.ParseCircles(responseText))
        {
            if (TargetScreen(circle.ScreenNumber, screens) is not { } screen) { continue; }
            var match = PointingTags.MatchingTextItem(circle.Label, (circle.X1 + circle.X2) / 2, (circle.Y1 + circle.Y2) / 2, TextOn(screen));
            if (!canSeeScreen && match is null) { continue; }
            // Circling text? Ring exactly that text.
            var first = match is null ? ToScreenPoint(circle.X1, circle.Y1, screen) : ToScreenPoint(match.CenterX - match.Width / 2.0, match.CenterY - match.Height / 2.0, screen);
            var second = match is null ? ToScreenPoint(circle.X2, circle.Y2, screen) : ToScreenPoint(match.CenterX + match.Width / 2.0, match.CenterY + match.Height / 2.0, screen);
            var area = Drawing.Rectangle.FromLTRB(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y), Math.Max(first.X, second.X), Math.Max(first.Y, second.Y));
            if (area.Width <= 4 || area.Height <= 4) { continue; }
            annotations.Add(new ScreenAnnotation.Ring(area));
        }
        foreach (var label in PointingTags.ParseLabels(responseText))
        {
            if (TargetScreen(label.ScreenNumber, screens) is not { } screen) { continue; }
            // A label naming text on screen goes exactly on that text.
            var match = PointingTags.MatchingTextItem(label.Text, label.X, label.Y, TextOn(screen));
            if (!canSeeScreen && match is null) { continue; }
            var point = match is null ? ToScreenPoint(label.X, label.Y, screen) : ToScreenPoint(match.CenterX, match.CenterY, screen);
            annotations.Add(new ScreenAnnotation.Callout(point, label.Text));
        }
        if (annotations.Count == 0) { return; }
        annotationClearCancellation?.Cancel();
        annotationOverlay.Show(annotations);
    }

    /// <summary>Clears drawings 9 s after BB finishes talking.</summary>
    private void ScheduleAnnotationClear()
    {
        annotationClearCancellation?.Cancel();
        var cancellation = annotationClearCancellation = new CancellationTokenSource();
        _ = Task.Delay(9000, cancellation.Token).ContinueWith(task =>
        {
            if (!task.IsCanceled) { dispatcher.BeginInvoke(annotationOverlay.Clear); }
        }, TaskScheduler.Default);
    }

    public void ClearAnnotations()
    {
        annotationClearCancellation?.Cancel();
        annotationOverlay.Clear();
    }

    // ——— Focus area ———

    public void BeginFocusRegionSelection()
    {
        MainWindowHiddenForSelection?.Invoke(true);
        focusRegionSelection.BeginSelection(selectedRegion =>
        {
            MainWindowHiddenForSelection?.Invoke(false);
            if (selectedRegion is not { } region) { return; }
            FocusRegion = region;
            focusRegionSelection.ShowIndicator(region);
            ShowStatusMessage("Area set — Brains will focus here · Ctrl+Win+S to clear");
            Log.Info($"🔲 Focus area active: {region.Width}×{region.Height}");
            Changed?.Invoke();
        });
    }

    public void ClearFocusRegion()
    {
        if (FocusRegion is null) { return; }
        FocusRegion = null;
        focusRegionSelection.HideIndicator();
        ShowStatusMessage("Looking at the whole screen again");
        Changed?.Invoke();
    }

    /// <summary>Settings › Screen › Test screen reading.</summary>
    public async Task<string> RunScreenReadingTestAsync()
    {
        try
        {
            var screens = await CaptureAndReadAsync(FocusRegion);
            var lineCount = screens.Sum(screen => screen.TextDescription.Split('\n').Length - 1);
            var preview = string.Join(" · ", screens.SelectMany(screen => screen.TextDescription.Split('\n').Skip(1)).Take(6).Select(line => line.Split(" @ ")[0]));
            return lineCount == 0
                ? "Brains captured your screen but couldn't read any text on it."
                : $"✅ Brains can see your screen — it read {lineCount} pieces of text, for example: {preview}";
        }
        catch (Exception exception)
        {
            return "Brains couldn't capture the screen: " + exception.Message;
        }
    }

    public void Shutdown()
    {
        currentResponseCancellation?.Cancel();
        Speech.StopPlayback();
        if (isRecording) { microphone.Stop(); }
        WhisperEngine.Shared.Stop();
        LocalVoiceEngine.Shared.Shutdown();
        ConversationStore.Shared.Flush();
        JobStore.Shared.Flush();
    }
}
