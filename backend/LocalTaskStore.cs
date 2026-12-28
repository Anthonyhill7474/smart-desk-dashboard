using System.Text.Json;

namespace SmartDeskDashboard.Api;

internal sealed record LocalTask(Guid Id, string Title, bool IsCompleted);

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
            return JsonSerializer.Deserialize<List<LocalTask>>(stream, JsonSerializerOptions.Web)
                ?? throw new JsonException("Expected a task list.");
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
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
