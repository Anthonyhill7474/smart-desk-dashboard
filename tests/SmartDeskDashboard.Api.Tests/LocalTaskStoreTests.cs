using System.Text.Json;
using SmartDeskDashboard.Api;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class LocalTaskStoreTests
{
    [Fact]
    public async Task ConcurrentCreatesPreserveEveryTask()
    {
        var directory = Directory.CreateTempSubdirectory("smart-desk-tasks-");
        try
        {
            var store = new LocalTaskStore(directory.FullName);
            var created = await Task.WhenAll(Enumerable.Range(1, 12)
                .Select(index => Task.Run(() => store.Create($"Task {index}"))));

            var restored = new LocalTaskStore(directory.FullName).List();
            Assert.Equal(created.OrderBy(task => task.Id), restored.OrderBy(task => task.Id));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void CorruptTaskFileIsNotOverwritten()
    {
        var directory = Directory.CreateTempSubdirectory("smart-desk-tasks-");
        try
        {
            const string corruptJson = "[";
            var path = Path.Combine(directory.FullName, "tasks.json");
            File.WriteAllText(path, corruptJson);

            var store = new LocalTaskStore(directory.FullName);
            Assert.Throws<JsonException>(() => store.Create("New task"));
            Assert.Equal(corruptJson, File.ReadAllText(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
