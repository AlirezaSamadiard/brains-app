using System.Text.Json;
using System.Text.Json.Serialization;
using BB.Agents;
using BB.Infra;

namespace BB.Jobs;

public enum JobStepKind { Thought, Tool, Result, Error }
public enum JobStatus { Queued, Running, Done, Failed, Cancelled }

public sealed class JobStep
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public JobStepKind Kind { get; set; }
    public string Text { get; set; } = "";
    public DateTime Date { get; set; } = DateTime.Now;
}

/// <summary>A background job ("BB agent, …") — the Windows twin of the Mac's BBJob.</summary>
public sealed class Job
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string AgentRawValue { get; set; } = "bb";
    public JobStatus Status { get; set; } = JobStatus.Queued;
    public List<JobStep> Steps { get; set; } = new();
    public string Result { get; set; } = "";
    public List<string> CreatedFiles { get; set; } = new();
    public List<string> AttachedFiles { get; set; } = new();
    public string? ScreenContext { get; set; }
    public Guid? RoutineId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public bool IsUnread { get; set; } = true;
    public bool StartedByVoice { get; set; }
    public List<string> FollowUps { get; set; } = new();
    /// <summary>The model conversation (OpenAI-style messages) so follow-ups continue it.</summary>
    public string? TranscriptJson { get; set; }

    [JsonIgnore] public BBAgent Agent => BBAgentInfo.FromId(AgentRawValue);
    [JsonIgnore] public bool IsActive => Status is JobStatus.Queued or JobStatus.Running;

    public Job Clone() => JsonSerializer.Deserialize<Job>(JsonSerializer.Serialize(this, JobStore.JsonOptions), JobStore.JsonOptions)!;
}

public sealed class Routine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Instructions { get; set; } = "";
    /// <summary>Minutes after midnight, local time.</summary>
    public int MinuteOfDay { get; set; }
    /// <summary>1 = Sunday … 7 = Saturday (same numbers as the Mac). Empty = every day.</summary>
    public List<int> Weekdays { get; set; } = new();
    public bool IsPaused { get; set; }
    public DateTime? LastRunAt { get; set; }
    public int ConsecutiveFailureCount { get; set; }

    [JsonIgnore] public string TimeText => $"{MinuteOfDay / 60:00}:{MinuteOfDay % 60:00}";

    [JsonIgnore]
    public string ScheduleText
    {
        get
        {
            if (Weekdays.Count == 0 || Weekdays.Count >= 7) { return $"Every day at {TimeText}"; }
            var names = new[] { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };
            return string.Join(", ", Weekdays.OrderBy(day => day).Select(day => names[(day - 1) % 7])) + $" at {TimeText}";
        }
    }

    public static int WeekdayNumber(DateTime date) => (int)date.DayOfWeek + 1;

    public DateTime? NextRunDate(DateTime after)
    {
        for (var dayOffset = 0; dayOffset <= 7; dayOffset++)
        {
            var candidate = after.Date.AddDays(dayOffset).AddMinutes(MinuteOfDay);
            if (candidate <= after) { continue; }
            if (Weekdays.Count == 0 || Weekdays.Contains(WeekdayNumber(candidate))) { return candidate; }
        }
        return null;
    }
}

/// <summary>
/// Jobs and routines, saved as JSON in %APPDATA%\BB. Nothing polls: routines
/// arm one timer for the next one due, and only while a routine exists.
/// All methods are called on the UI thread (the runner marshals to it).
/// </summary>
public sealed class JobStore
{
    public static JobStore Shared { get; } = new();

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly object storeLock = new();
    private List<Job> jobs = new();
    private List<Routine> routines = new();
    private Timer? routineTimer;
    private CancellationTokenSource? pendingSave;

    /// <summary>Raised after any change (on whatever thread made it).</summary>
    public event Action? Changed;
    /// <summary>Raised when a routine is due and should run.</summary>
    public event Action<Routine>? RoutineDue;

    public Guid? SelectedJobId { get; set; }

    public static string JobsFile => Path.Combine(Paths.RoamingDirectory, "jobs.json");
    public static string RoutinesFile => Path.Combine(Paths.RoamingDirectory, "routines.json");
    public static string WorkspaceDirectory => Paths.JobsWorkspaceDirectory;

    private JobStore() => Reload();

    /// <summary>Reads jobs and routines from disk (also used by tests with a temp folder).</summary>
    public void Reload()
    {
        lock (storeLock)
        {
            jobs = ReadList<Job>(JobsFile);
            foreach (var job in jobs.Where(job => job.IsActive))
            {
                // A job that was running when BB quit can't resume mid-step.
                job.Status = JobStatus.Failed;
                job.Steps.Add(new JobStep { Kind = JobStepKind.Error, Text = "Brains was closed while this job was running. Ask again to retry." });
            }
            routines = ReadList<Routine>(RoutinesFile);
        }
        ArmRoutineTimer();
    }

    private static List<T> ReadList<T>(string file)
    {
        try
        {
            if (File.Exists(file)) { return JsonSerializer.Deserialize<List<T>>(File.ReadAllText(file), JsonOptions) ?? new(); }
        }
        catch (Exception exception)
        {
            Log.Error($"Couldn't read {Path.GetFileName(file)}", exception);
        }
        return new();
    }

    public List<Job> Jobs { get { lock (storeLock) { return jobs.Select(job => job.Clone()).ToList(); } } }
    public List<Routine> Routines { get { lock (storeLock) { return routines.ToList(); } } }
    public List<Job> ActiveJobs => Jobs.Where(job => job.IsActive).ToList();
    public int UnreadFinishedCount { get { lock (storeLock) { return jobs.Count(job => !job.IsActive && job.IsUnread); } } }

    public Job? Get(Guid id) { lock (storeLock) { return jobs.FirstOrDefault(job => job.Id == id)?.Clone(); } }

    public static string MakeTitle(string prompt)
    {
        var firstLine = prompt.Split('\n').FirstOrDefault()?.Trim() ?? "";
        if (firstLine.Length == 0) { return "New job"; }
        return firstLine.Length > 60 ? firstLine[..57] + "…" : firstLine;
    }

    public Job AddJob(string prompt, BBAgent agent, string? screenContext = null, IEnumerable<string>? attachedFiles = null, Guid? routineId = null)
    {
        var job = new Job
        {
            Title = MakeTitle(prompt),
            Prompt = prompt,
            AgentRawValue = BBAgentInfo.Id(agent),
            ScreenContext = screenContext,
            AttachedFiles = attachedFiles?.ToList() ?? new(),
            RoutineId = routineId,
        };
        lock (storeLock)
        {
            jobs.Insert(0, job);
            if (jobs.Count > 200) { jobs.RemoveRange(200, jobs.Count - 200); }
        }
        ScheduleSave();
        return job.Clone();
    }

    public void Update(Guid id, Action<Job> change)
    {
        lock (storeLock)
        {
            var job = jobs.FirstOrDefault(candidate => candidate.Id == id);
            if (job is null) { return; }
            change(job);
            job.UpdatedAt = DateTime.Now;
        }
        ScheduleSave();
    }

    public void AppendStep(Guid id, JobStepKind kind, string text) =>
        Update(id, job => job.Steps.Add(new JobStep { Kind = kind, Text = text }));

    public void MarkRead(Guid id)
    {
        if (Get(id) is { IsUnread: true }) { Update(id, job => job.IsUnread = false); }
    }

    public void DeleteJob(Guid id)
    {
        lock (storeLock) { jobs.RemoveAll(job => job.Id == id); }
        if (SelectedJobId == id) { SelectedJobId = null; }
        ScheduleSave();
    }

    public void ClearFinishedJobs()
    {
        lock (storeLock) { jobs.RemoveAll(job => !job.IsActive); }
        SelectedJobId = null;
        ScheduleSave();
    }

    // MARK: Routines

    public Routine AddRoutine(string title, string instructions, int minuteOfDay, IEnumerable<int> weekdays)
    {
        var routine = new Routine { Title = title, Instructions = instructions, MinuteOfDay = Math.Clamp(minuteOfDay, 0, 1439), Weekdays = weekdays.ToList() };
        lock (storeLock) { routines.Add(routine); }
        SaveRoutines();
        ArmRoutineTimer();
        return routine;
    }

    public void SetRoutinePaused(Guid id, bool isPaused)
    {
        lock (storeLock)
        {
            var routine = routines.FirstOrDefault(candidate => candidate.Id == id);
            if (routine is null) { return; }
            routine.IsPaused = isPaused;
            if (!isPaused) { routine.ConsecutiveFailureCount = 0; }
        }
        SaveRoutines();
        ArmRoutineTimer();
    }

    public void DeleteRoutine(Guid id)
    {
        lock (storeLock) { routines.RemoveAll(routine => routine.Id == id); }
        SaveRoutines();
        ArmRoutineTimer();
    }

    public void RunRoutineNow(Guid id)
    {
        var routine = Routines.FirstOrDefault(candidate => candidate.Id == id);
        if (routine is not null) { RoutineDue?.Invoke(routine); }
    }

    public void RoutineFinished(Guid id, bool succeeded)
    {
        lock (storeLock)
        {
            var routine = routines.FirstOrDefault(candidate => candidate.Id == id);
            if (routine is null) { return; }
            routine.ConsecutiveFailureCount = succeeded ? 0 : routine.ConsecutiveFailureCount + 1;
            // Don't retry forever: pause after three failures in a row.
            if (routine.ConsecutiveFailureCount >= 3) { routine.IsPaused = true; }
        }
        SaveRoutines();
    }

    /// <summary>Call after the PC wakes: missed runs from today run once.</summary>
    public void HandleWake() => ArmRoutineTimer();

    private void ArmRoutineTimer()
    {
        routineTimer?.Dispose();
        routineTimer = null;
        var now = DateTime.Now;
        RunMissedRoutines(now);
        var nextDates = Routines.Where(routine => !routine.IsPaused).Select(routine => routine.NextRunDate(now)).OfType<DateTime>().ToList();
        if (nextDates.Count == 0) { return; }
        var delay = nextDates.Min() - now + TimeSpan.FromSeconds(1);
        routineTimer = new Timer(_ => ArmRoutineTimer(), null, delay < TimeSpan.Zero ? TimeSpan.Zero : delay, Timeout.InfiniteTimeSpan);
    }

    private void RunMissedRoutines(DateTime now)
    {
        var dueRoutines = new List<Routine>();
        lock (storeLock)
        {
            foreach (var routine in routines.Where(routine => !routine.IsPaused))
            {
                var todaysRun = now.Date.AddMinutes(routine.MinuteOfDay);
                if (todaysRun > now || now - todaysRun >= TimeSpan.FromHours(6)) { continue; }
                if (routine.Weekdays.Count > 0 && !routine.Weekdays.Contains(Routine.WeekdayNumber(now))) { continue; }
                if ((routine.LastRunAt ?? DateTime.MinValue) >= todaysRun) { continue; }
                routine.LastRunAt = now;
                dueRoutines.Add(routine);
            }
        }
        if (dueRoutines.Count == 0) { return; }
        SaveRoutines();
        foreach (var routine in dueRoutines) { RoutineDue?.Invoke(routine); }
    }

    // MARK: Saving

    private void ScheduleSave()
    {
        Changed?.Invoke();
        pendingSave?.Cancel();
        var cancellation = pendingSave = new CancellationTokenSource();
        _ = Task.Delay(800, cancellation.Token).ContinueWith(task =>
        {
            if (task.IsCanceled) { return; }
            string json;
            lock (storeLock) { json = JsonSerializer.Serialize(jobs, JsonOptions); }
            WriteAtomically(JobsFile, json);
        }, TaskScheduler.Default);
    }

    private void SaveRoutines()
    {
        string json;
        lock (storeLock) { json = JsonSerializer.Serialize(routines, JsonOptions); }
        WriteAtomically(RoutinesFile, json);
        Changed?.Invoke();
    }

    /// <summary>Writes pending changes right away (when BB quits).</summary>
    public void Flush()
    {
        pendingSave?.Cancel();
        string json;
        lock (storeLock) { json = JsonSerializer.Serialize(jobs, JsonOptions); }
        WriteAtomically(JobsFile, json);
    }

    private static void WriteAtomically(string file, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporaryFile = file + ".tmp";
            File.WriteAllText(temporaryFile, json);
            File.Move(temporaryFile, file, overwrite: true);
        }
        catch (Exception exception)
        {
            Log.Error($"Couldn't save {Path.GetFileName(file)}", exception);
        }
    }
}
