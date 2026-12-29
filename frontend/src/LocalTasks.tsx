import { useEffect, useState, type Dispatch, type SetStateAction } from 'react';
import { completeTask, createTask, getTasks, isTaskStorageCorrupted, removeTask, type LocalTask } from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';

type TaskError = { message: string; retry: () => void };
export const taskStorageError = 'Task storage is corrupted. Stop the backend and back up tasks.json before repairing it or restoring a valid backup. Restart the backend, then tap Retry.';

export function LocalTasks({ title, onTitleChange }: { title: string; onTitleChange: Dispatch<SetStateAction<string>> }) {
  const [tasks, setTasks] = useState<LocalTask[]>();
  const [loadAttempt, setLoadAttempt] = useState(0);
  const [loadError, setLoadError] = useState<string>();
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<TaskError>();

  useEffect(() => {
    const controller = new AbortController();
    getTasks(controller.signal).then(result => {
      if (!controller.signal.aborted) setTasks(result);
    }, error => {
      if (!controller.signal.aborted) {
        setLoadError(isTaskStorageCorrupted(error) ? taskStorageError : 'Tasks unavailable.');
      }
    });
    return () => controller.abort();
  }, [loadAttempt]);

  async function save(operation: () => Promise<void>, message: string) {
    setSaving(true);
    setSaveError(undefined);
    try {
      await operation();
    } catch (error) {
      if (isTaskStorageCorrupted(error)) {
        setTasks(undefined);
        setLoadError(taskStorageError);
      } else {
        setSaveError({ message, retry: () => { void save(operation, message); } });
      }
    } finally {
      setSaving(false);
    }
  }

  const completed = tasks?.filter(task => task.isCompleted).length ?? 0;

  return (
    <section className="local-tasks" aria-label="Tasks">
      <div className="dashboard-panel local-tasks__panel">
        <h2>Task list</h2>
        {loadError ? (
          <ErrorState message={loadError} onRetry={() => {
            setLoadError(undefined);
            setLoadAttempt(attempt => attempt + 1);
          }} />
        ) : !tasks ? (
          <LoadingState message="Loading tasks…" />
        ) : (
          <>
            <form className="local-tasks__form" onSubmit={event => {
              event.preventDefault();
              if (saving || !title.trim()) return;
              void save(async () => {
                const task = await createTask(title.trim());
                setTasks([...tasks, task]);
                onTitleChange(current => current === title ? '' : current);
              }, 'Could not save the task.');
            }}>
              <label htmlFor="local-task-title">Task title</label>
              <input id="local-task-title" type="text" required disabled={saving} value={title}
                onInput={event => {
                  onTitleChange(event.currentTarget.value);
                  setSaveError(undefined);
                }} />
              <button className="button--primary" type="submit" disabled={saving || !title.trim()}>Add task</button>
            </form>
            <div className="local-tasks__feedback">
              {saving && <LoadingState message="Saving tasks…" />}
              {saveError && <ErrorState message={saveError.message} onRetry={saveError.retry} />}
            </div>
            {tasks.length === 0 ? <EmptyState message="No tasks yet." /> : (
              <ul className="local-tasks__list" role="list" tabIndex={0} aria-label="Local tasks" data-subview-scroll>
                {tasks.map(task => (
                  <li key={task.id}>
                    <div>
                      <span>{task.title}</span>
                      {task.isCompleted && <span className="local-tasks__completed">Completed</span>}
                    </div>
                    <div className="local-tasks__actions">
                      {!task.isCompleted && (
                        <button type="button" disabled={saving} aria-label={`Complete ${task.title}`}
                          onClick={() => void save(async () => {
                            const completed = await completeTask(task.id);
                            setTasks(tasks.map(item => item.id === task.id ? completed : item));
                          }, 'Could not complete the task.')}>Complete</button>
                      )}
                      <button type="button" disabled={saving} aria-label={`Remove ${task.title}`}
                        onClick={() => void save(async () => {
                          await removeTask(task.id);
                          setTasks(tasks.filter(item => item.id !== task.id));
                        }, 'Could not remove the task.')}>Remove</button>
                    </div>
                  </li>
                ))}
              </ul>
            )}
          </>
        )}
      </div>
      {tasks && tasks.length > 0 && (
        <section className="dashboard-panel local-tasks__summary" aria-labelledby="task-completion-title">
          <h2 id="task-completion-title">Task completion</h2>
          <p className="local-tasks__total">{completed} of {tasks.length} complete</p>
          <progress className="productivity__progress" aria-labelledby="task-completion-title"
            value={completed} max={tasks.length} />
          <p>{tasks.length - completed} remaining</p>
        </section>
      )}
    </section>
  );
}
