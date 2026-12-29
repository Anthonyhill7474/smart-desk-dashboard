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
            var store = new LocalTaskStore(directory.FullName, TimeProvider.System);
            var created = await Task.WhenAll(Enumerable.Range(1, 12)
                .Select(index => Task.Run(() => store.Create($"Task {index}"))));

            var restored = new LocalTaskStore(directory.FullName, TimeProvider.System).List();
            Assert.Equal(created.OrderBy(task => task.Id), restored.OrderBy(task => task.Id));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void PrioritiesRollOverAtMelbourneMidnightAndPreserveTasksAndCompletion()
    {
        var directory = Directory.CreateTempSubdirectory("smart-desk-tasks-");
        try
        {
            // Two seconds either side of the day that ends daylight saving.
            var clock = new PriorityClock(new DateTimeOffset(2026, 4, 4, 12, 59, 59, TimeSpan.Zero));
            var date = new DateOnly(2026, 4, 4);
            var store = new LocalTaskStore(directory.FullName, clock);
            var open = store.Create("Review fixtures");
            var complete = store.Create("Check controls");
            Assert.Equal(date, store.ListPriorities().Date);
            Assert.Equal(1000, store.ListPriorities().RefreshAfterMs);
            Assert.Equal(PriorityUpdate.MissingTask, store.SetPriority(date, Guid.NewGuid(), true, out _));
            Assert.Equal(PriorityUpdate.Saved, store.SetPriority(date, complete.Id, true, out _));
            store.Complete(complete.Id);
            var restored = new LocalTaskStore(directory.FullName, clock);
            Assert.Equal(complete.Id, Assert.Single(restored.ListPriorities().Priorities).Id);
            Assert.True(Assert.Single(restored.ListPriorities().Priorities).IsCompleted);
            Assert.Equal(PriorityUpdate.Saved, restored.SetPriority(date, complete.Id, true, out _));

            clock.Now = clock.Now.AddSeconds(2);
            var tomorrow = date.AddDays(1);
            var next = restored.ListPriorities();
            Assert.Equal(tomorrow, next.Date);
            Assert.Equal(25 * 60 * 60 * 1000 - 1000, next.RefreshAfterMs);
            Assert.Empty(next.Priorities);
            Assert.Equal(open.Id, Assert.Single(next.AvailableTasks).Id);
            Assert.Equal(2, restored.List().Count);
            Assert.Equal(PriorityUpdate.DayChanged, restored.SetPriority(date, open.Id, true, out _));
            Assert.Equal(PriorityUpdate.DayChanged, restored.SetPriority(date, complete.Id, false, out _));
            Assert.Equal(PriorityUpdate.CompletedTask, restored.SetPriority(tomorrow, complete.Id, true, out _));
            Assert.Equal(PriorityUpdate.Saved, restored.SetPriority(tomorrow, open.Id, true, out _));
            Assert.True(restored.Remove(open.Id));
            Assert.Empty(restored.ListPriorities().Priorities);
            Assert.Equal(PriorityUpdate.MissingTask, restored.SetPriority(tomorrow, open.Id, false, out _));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class PriorityClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData("[")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    [InlineData("""[{"id":"b56d2211-70a4-4fae-a521-3f22e3985d12","title":"Task","isCompleted":false,"priorityDate":"not a date"}]""")]
    public void CorruptTaskFileIsRejectedWithoutChangingItsBytes(string corruptJson)
    {
        var directory = Directory.CreateTempSubdirectory("smart-desk-tasks-");
        try
        {
            var path = Path.Combine(directory.FullName, "tasks.json");
            var store = new LocalTaskStore(directory.FullName, TimeProvider.System);
            Assert.Empty(store.List());

            var original = Encoding.UTF8.GetBytes($"  {corruptJson}\r\n");
            File.WriteAllBytes(path, original);
            var id = Guid.NewGuid();
            Assert.Throws<TaskStorageCorruptedException>(() => store.List());
            Assert.Throws<TaskStorageCorruptedException>(() => store.ListPriorities());
            Assert.Throws<TaskStorageCorruptedException>(() => store.SetPriority(new(2026, 4, 4), id, true, out _));
            Assert.Throws<TaskStorageCorruptedException>(() => store.SetPriority(new(2026, 4, 4), id, false, out _));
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
