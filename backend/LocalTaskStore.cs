using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

internal sealed record LocalTask(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Title,
    [property: JsonRequired] bool IsCompleted,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? PriorityDate = null);

internal sealed record DailyPriorities(
    DateOnly Date, long RefreshAfterMs, IReadOnlyList<LocalTask> Priorities, IReadOnlyList<LocalTask> AvailableTasks);

internal enum PriorityUpdate { Saved, MissingTask, CompletedTask, DayChanged }

internal sealed class TaskStorageCorruptedException(JsonException cause)
    : Exception("The task store contains invalid JSON data.", cause);

internal sealed class LocalTaskStore(string dataDirectory, TimeProvider clock)
{
    private static readonly TimeZoneInfo PriorityZone = TimeZoneInfo.FindSystemTimeZoneById("Australia/Melbourne");
    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerOptions.Web)
    {
        AllowDuplicateProperties = false
    };
    private readonly string filePath = Path.Combine(dataDirectory, "tasks.json");
    private readonly Lock gate = new();

    public IReadOnlyList<LocalTask> List()
    {
        lock (gate)
            return Read();
    }

    public LocalTask Create(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        lock (gate)
        {
            var tasks = Read();
            var task = new LocalTask(Guid.NewGuid(), title.Trim(), IsCompleted: false);
            tasks.Add(task);
            Save(tasks);
            return task;
        }
    }

    public LocalTask? Complete(Guid id)
    {
        lock (gate)
        {
            var tasks = Read();
            var index = tasks.FindIndex(task => task.Id == id);
            if (index < 0)
                return null;

            var task = tasks[index];
            if (task.IsCompleted)
                return task;

            var completed = task with { IsCompleted = true };
            tasks[index] = completed;
            Save(tasks);
            return completed;
        }
    }

    public bool Remove(Guid id)
    {
        lock (gate)
        {
            var tasks = Read();
            var index = tasks.FindIndex(task => task.Id == id);
            if (index < 0)
                return false;

            tasks.RemoveAt(index);
            Save(tasks);
            return true;
        }
    }

    public DailyPriorities ListPriorities()
    {
        lock (gate)
        {
            var tasks = Read();
            return CreatePriorities(tasks, clock.GetUtcNow());
        }
    }

    public PriorityUpdate SetPriority(DateOnly date, Guid id, bool assigned, out DailyPriorities? snapshot)
    {
        lock (gate)
        {
            snapshot = null;
            var tasks = Read();
            var now = clock.GetUtcNow();
            if (date != PriorityDate(now))
                return PriorityUpdate.DayChanged;

            var index = tasks.FindIndex(task => task.Id == id);
            if (index < 0)
                return PriorityUpdate.MissingTask;

            var task = tasks[index];
            if (assigned && task.PriorityDate != date)
            {
                if (task.IsCompleted)
                    return PriorityUpdate.CompletedTask;
                tasks[index] = task with { PriorityDate = date };
                Save(tasks);
            }
            else if (!assigned && task.PriorityDate == date)
            {
                tasks[index] = task with { PriorityDate = null };
                Save(tasks);
            }

            snapshot = CreatePriorities(tasks, now);
            return PriorityUpdate.Saved;
        }
    }

    private static DateOnly PriorityDate(DateTimeOffset now) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, PriorityZone).DateTime);

    private static DailyPriorities CreatePriorities(List<LocalTask> tasks, DateTimeOffset now)
    {
        var date = PriorityDate(now);
        var nextMidnight = TimeZoneInfo.ConvertTimeToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), PriorityZone);
        return new DailyPriorities(date, (long)Math.Ceiling((nextMidnight - now).TotalMilliseconds),
            tasks.Where(task => task.PriorityDate == date).ToArray(),
            tasks.Where(task => !task.IsCompleted && task.PriorityDate != date).ToArray());
    }

    private List<LocalTask> Read()
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            var tasks = JsonSerializer.Deserialize<List<LocalTask>>(stream, FileJson);
            if (tasks is null || tasks.Any(task =>
                task is null || task.Id == Guid.Empty || string.IsNullOrWhiteSpace(task.Title)) ||
                tasks.Select(task => task.Id).Distinct().Count() != tasks.Count)
                throw new JsonException("Expected an array of valid tasks.");

            return tasks;
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (JsonException exception)
        {
            throw new TaskStorageCorruptedException(exception);
        }
    }

    private void Save(List<LocalTask> tasks)
    {
        Directory.CreateDirectory(dataDirectory);
        var temporaryPath = Path.Combine(dataDirectory, $"tasks-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = File.Open(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, tasks, FileJson);
                stream.Flush(flushToDisk: true);
            }

            // Replace the file only after the new list has been written successfully.
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
