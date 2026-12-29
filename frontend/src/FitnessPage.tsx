import type { ReactNode } from 'react';
import type { FitnessSnapshot } from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';
import { SubviewNavigation } from './SubviewNavigation';
import type { FitnessView } from './useFitness';

export type FitnessSubview = 'overview' | 'nutrition' | 'training';

const fullDate = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeZone: 'UTC' });
const shortDate = new Intl.DateTimeFormat(undefined, { month: 'short', day: 'numeric', timeZone: 'UTC' });
const readTime = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });
const number = new Intl.NumberFormat(undefined, { maximumFractionDigits: 2 });
const dayMs = 86_400_000;

function weekRange(start: string) {
  const first = new Date(start);
  return fullDate.formatRange(first, new Date(first.getTime() + 6 * dayMs));
}

function FitnessFeedback({ fitness, compact = false }: { fitness: FitnessView; compact?: boolean }) {
  const { status, reading, retry } = fitness;
  return (
    <>
      {status === 'loading' && <LoadingState message="Loading fitness…" />}
      {(status === 'unavailable' || status === 'error') && (
        <ErrorState message={status === 'unavailable' ? 'Fitness unavailable.' : 'Could not load fitness.'}
          onRetry={compact ? undefined : retry} />
      )}
      {reading && status !== 'ready' && (
        <p className="fitness__detail" role="status">
          Last loaded <time dateTime={reading.readAt}>{readTime.format(new Date(reading.readAt))}</time>
        </p>
      )}
      {reading?.snapshot.status === 'empty' && <EmptyState message="No fitness records." />}
      {reading?.snapshot.status === 'invalid' && <ErrorState message="Fitness fixture contains no valid records." />}
      {reading?.snapshot.status === 'partial' && <p className="fitness__detail" role="status">Some fitness records are invalid.</p>}
    </>
  );
}

function hasFitnessData(snapshot?: FitnessSnapshot): snapshot is FitnessSnapshot {
  return snapshot?.status === 'available' || snapshot?.status === 'partial';
}

export function FitnessSummary({ fitness }: { fitness: FitnessView }) {
  const snapshot = fitness.reading?.snapshot;
  const weight = snapshot?.weeklyBodyweight.at(-1);
  const training = snapshot?.weeklyTraining.at(-1);
  const nutrition = snapshot?.dailyNutrition.at(-1);
  return (
    <section className="fitness-summary" aria-label="Fitness summary">
      <FitnessFeedback fitness={fitness} compact />
      {hasFitnessData(snapshot) && (
        <>
          {weight && <p>{number.format(weight.averageKilograms)} kg weekly average · {weekRange(weight.weekStart)}</p>}
          {training && <p>{training.sessionCount} recorded {training.sessionCount === 1 ? 'session' : 'sessions'} · {weekRange(training.weekStart)}</p>}
          {!weight && !training && nutrition && <p>Nutrition logged · {fullDate.format(new Date(nutrition.date))}</p>}
          <p>Synthetic fitness data</p>
        </>
      )}
    </section>
  );
}

function Metric({ label, value, detail }: { label: string; value: string; detail?: string }) {
  return (
    <div className="dashboard-panel fitness__card">
      <h2>{label}</h2>
      <p className="fitness__value">{value}</p>
      {detail && <p className="fitness__detail">{detail}</p>}
    </div>
  );
}

function HistoryChart({ title, unit, points, zeroBaseline = false }: {
  title: string;
  unit: string;
  points: { date: string; value: number }[];
  zeroBaseline?: boolean;
}) {
  if (points.length === 0) {
    return (
      <section className="dashboard-panel fitness__card">
        <h2>{title}</h2>
        <EmptyState message="No readings recorded." />
      </section>
    );
  }

  const end = Date.parse(points[points.length - 1].date);
  const start = Math.max(Date.parse('0000-01-01'), end - 6 * dayMs);
  const recent = points.filter(point => Date.parse(point.date) >= start);
  const min = recent.reduce((lowest, point) => Math.min(lowest, point.value), Infinity);
  const max = recent.reduce((highest, point) => Math.max(highest, point.value), 0);
  const lower = zeroBaseline ? 0 : Math.max(0, Math.floor(min - 0.01));
  const upper = Math.max(lower + 1, Math.ceil(max));
  const range = fullDate.formatRange(new Date(start), new Date(end));
  const days = Array.from({ length: (end - start) / dayMs + 1 }, (_, index) => new Date(start + index * dayMs));
  const accessibleValues = recent.map(({ date, value }) => `${fullDate.format(new Date(date))}, ${number.format(value)} ${unit}`);

  return (
    <section className="dashboard-panel fitness__card">
      <h2>{title}</h2>
      <p className="fitness__detail">{range}</p>
      <div className="fitness__chart" role="img" aria-label={`${title} in ${unit}, ${range}. ${accessibleValues.join('; ')}`}>
        <div className="fitness__axis" aria-hidden="true">
          <span>{number.format(upper)} {unit}</span>
          <span>{number.format(lower)} {unit}</span>
        </div>
        <div className="fitness__plot" aria-hidden="true">
          {days.map(day => {
            const date = day.toISOString().slice(0, 10);
            return (
              <div className="fitness__day" key={date}>
                {recent.filter(point => point.date === date).map(({ value }, index) => {
                  const level = `${100 * (value - lower) / (upper - lower)}%`;
                  return zeroBaseline
                    ? <span key={index} className="fitness__bar" style={{ height: level }} />
                    : <span key={index} className="fitness__point" style={{ bottom: level }} />;
                })}
              </div>
            );
          })}
        </div>
        <div className="fitness__dates" aria-hidden="true">
          <time dateTime={days[0].toISOString().slice(0, 10)}>{shortDate.format(days[0])}</time>
          <time dateTime={new Date(end).toISOString().slice(0, 10)}>{shortDate.format(new Date(end))}</time>
        </div>
      </div>
    </section>
  );
}

function SessionList({ sessions }: { sessions: FitnessSnapshot['trainingSessions'] }) {
  return sessions.length === 0 ? <EmptyState message="No training sessions recorded." /> : (
    <ul className="fitness__sessions">
      {[...sessions].reverse().map(({ date, name }, index) => (
        <li key={index}><strong>{name}</strong><time dateTime={date}>{fullDate.format(new Date(date))}</time></li>
      ))}
    </ul>
  );
}

function Overview({ snapshot }: { snapshot: FitnessSnapshot }) {
  const weight = snapshot.weeklyBodyweight.at(-1);
  const training = snapshot.weeklyTraining.at(-1);
  const nutrition = snapshot.dailyNutrition.at(-1);
  return (
    <>
      <div className="fitness__grid fitness__grid--metrics">
        <Metric label="Weekly average" value={weight ? `${number.format(weight.averageKilograms)} kg` : 'No bodyweight'}
          detail={weight && `${weekRange(weight.weekStart)} · ${weight.readingCount} ${weight.readingCount === 1 ? 'reading' : 'readings'}`} />
        <Metric label="Weekly training" value={training ? `${training.sessionCount} ${training.sessionCount === 1 ? 'session' : 'sessions'}` : 'No sessions'}
          detail={training && weekRange(training.weekStart)} />
        <Metric label="Nutrition" value={nutrition ? 'Logged' : 'No entries'} detail={nutrition && fullDate.format(new Date(nutrition.date))} />
      </div>
      <div className="fitness__grid fitness__grid--details">
        <HistoryChart title="Bodyweight history" unit="kg"
          points={snapshot.bodyweight.map(({ date, kilograms }) => ({ date, value: kilograms }))} />
        <section className="dashboard-panel fitness__card">
          <h2>Recent training</h2>
          <SessionList sessions={snapshot.trainingSessions.slice(-3)} />
        </section>
      </div>
    </>
  );
}

function Nutrition({ snapshot }: { snapshot: FitnessSnapshot }) {
  const latest = snapshot.dailyNutrition.at(-1);
  if (!latest) return <EmptyState message="No nutrition entries recorded." />;

  const { date, caloriesKcal, proteinGrams, carbohydratesGrams, fatGrams, entryCount } = latest;
  return (
    <>
      <div className="fitness__grid fitness__grid--metrics">
        <Metric label="Energy" value={`${number.format(caloriesKcal)} kcal`} detail={fullDate.format(new Date(date))} />
        <Metric label="Protein" value={`${number.format(proteinGrams)} g`} />
        <Metric label="Entries" value={number.format(entryCount)} />
      </div>
      <div className="fitness__grid fitness__grid--details">
        <HistoryChart title="Recorded energy" unit="kcal" zeroBaseline
          points={snapshot.dailyNutrition.map(day => ({ date: day.date, value: day.caloriesKcal }))} />
        <section className="dashboard-panel fitness__card">
          <h2>Macros · {fullDate.format(new Date(date))}</h2>
          <dl className="fitness__macros">
            <div><dt>Protein</dt><dd>{number.format(proteinGrams)} g</dd></div>
            <div><dt>Carbohydrates</dt><dd>{number.format(carbohydratesGrams)} g</dd></div>
            <div><dt>Fat</dt><dd>{number.format(fatGrams)} g</dd></div>
          </dl>
        </section>
      </div>
    </>
  );
}

function Training({ snapshot }: { snapshot: FitnessSnapshot }) {
  const weekly = snapshot.weeklyTraining.at(-1);
  return (
    <div className="fitness__grid fitness__grid--details">
      <section className="dashboard-panel fitness__card">
        <h2>Session history</h2>
        <div className="fitness__session-history" role="region" aria-label="Recorded training sessions"
          tabIndex={0} data-subview-scroll>
          <SessionList sessions={snapshot.trainingSessions} />
        </div>
      </section>
      <Metric label="Latest recorded week" value={weekly ? `${weekly.sessionCount} ${weekly.sessionCount === 1 ? 'session' : 'sessions'}` : 'No sessions'}
        detail={weekly && weekRange(weekly.weekStart)} />
    </div>
  );
}

export function FitnessPage({ fitness, subview, onSelectSubview }: {
  fitness: FitnessView;
  subview: FitnessSubview;
  onSelectSubview: (view: FitnessSubview) => void;
}) {
  const snapshot = fitness.reading?.snapshot;
  function content(view: (snapshot: FitnessSnapshot) => ReactNode) {
    return hasFitnessData(snapshot) ? <div className="fitness__content">{view(snapshot)}</div> : null;
  }
  return (
    <div className="fitness">
      <SubviewNavigation
        heading={<div><h1>{{ overview: 'Fitness overview', nutrition: 'Nutrition log', training: 'Training log' }[subview]}</h1>
          <p className="fitness__detail">Synthetic fitness data</p></div>}
        label="Fitness views" activeId={subview} onSelect={onSelectSubview}
        feedback={<FitnessFeedback fitness={fitness} />}
        views={[
          { id: 'overview', label: 'Overview', content: content(data => <Overview snapshot={data} />) },
          { id: 'nutrition', label: 'Nutrition', content: content(data => <Nutrition snapshot={data} />) },
          { id: 'training', label: 'Training', content: content(data => <Training snapshot={data} />) },
        ]}
      />
    </div>
  );
}
