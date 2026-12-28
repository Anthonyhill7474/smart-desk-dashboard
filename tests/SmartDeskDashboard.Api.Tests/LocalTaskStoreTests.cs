using System.Text;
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

    [Theory]
    [InlineData("[")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    public void CorruptTaskFileIsRejectedWithoutChangingItsBytes(string corruptJson)
    {
        var directory = Directory.CreateTempSubdirectory("smart-desk-tasks-");
        try
        {
            var path = Path.Combine(directory.FullName, "tasks.json");
            var store = new LocalTaskStore(directory.FullName);
            Assert.Empty(store.List());

            var original = Encoding.UTF8.GetBytes($"  {corruptJson}\r\n");
            File.WriteAllBytes(path, original);
            var id = Guid.NewGuid();
            Assert.Throws<TaskStorageCorruptedException>(() => store.List());
            Assert.Throws<TaskStorageCorruptedException>(() => store.Create("New task"));
            Assert.Throws<TaskStorageCorruptedException>(() => store.Complete(id));
            Assert.Throws<TaskStorageCorruptedException>(() => store.Remove(id));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
