using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

internal sealed record LocalTask(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Title,
    [property: JsonRequired] bool IsCompleted);

internal sealed class TaskStorageCorruptedException(JsonException cause)
    : Exception("The task store contains invalid JSON data.", cause);

internal sealed class LocalTaskStore(string dataDirectory)
{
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

    private List<LocalTask> Read()
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            var tasks = JsonSerializer.Deserialize<List<LocalTask>>(stream, JsonSerializerOptions.Web);
            if (tasks is null || tasks.Any(task =>
                task is null || task.Id == Guid.Empty || string.IsNullOrWhiteSpace(task.Title)))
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
                JsonSerializer.Serialize(stream, tasks, JsonSerializerOptions.Web);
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
