import { useEffect, useId, useRef } from 'react';
import type { InvestmentInstrument } from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';
import { SubviewNavigation } from './SubviewNavigation';
import type { InvestmentView } from './useInvestments';

export type InvestmentSubview = 'watchlist' | 'history';

const quoteDate = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short', timeZone: 'UTC' });
const historyDate = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeZone: 'UTC' });
const priceFormat = new Intl.NumberFormat(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const changeFormat = new Intl.NumberFormat(undefined, {
  signDisplay: 'exceptZero', minimumFractionDigits: 2, maximumFractionDigits: 2,
});

function price(value: number, currency: string) {
  return `${currency} ${priceFormat.format(value)}`;
}

function dailyChange({ quote, currency }: InvestmentInstrument) {
  return `${currency} ${changeFormat.format(quote.dailyChange)} (${changeFormat.format(quote.dailyChangePercent)}%)`;
}

function QuoteTime({ value }: { value: string }) {
  return <time dateTime={value}>{quoteDate.format(new Date(value))} UTC</time>;
}

function marketStatus({ marketStatus }: InvestmentInstrument) {
  return marketStatus === 'open' ? 'Open' : 'Closed';
}

function delayLabel({ quote }: InvestmentInstrument) {
  return quote.isDelayed ? `Delayed ${quote.delayMinutes} min` : 'No simulated delay';
}

function InvestmentStatus({ investments }: { investments: InvestmentView }) {
  const { status, snapshot, retry } = investments;
  if (status === 'loading') {
    return <LoadingState message={snapshot ? 'Refreshing investments…' : 'Loading investments…'} />;
  }
  if (status === 'unavailable' || status === 'error') {
    const message = status === 'unavailable' ? 'Investments unavailable.' : 'Could not load investments.';
    return (
      <div className="investments__feedback">
        <ErrorState message={message} onRetry={retry} />
        {snapshot?.status === 'available' && (
          <p role="status">Stale market data · Snapshot <QuoteTime value={snapshot.asOf} /></p>
        )}
      </div>
    );
  }
  if (snapshot?.status === 'empty') return <EmptyState message="The investment watchlist is empty." />;
  if (snapshot?.status === 'invalidConfiguration') {
    return <ErrorState message="The investment watchlist configuration is invalid." />;
  }
  return null;
}

export function InvestmentSummary({ investments }: { investments: InvestmentView }) {
  const first = investments.snapshot?.instruments[0];
  return (
    <section aria-label="Investment summary" className="investment-summary">
      <InvestmentStatus investments={investments} />
      {first && <>
        <p><strong>{first.symbol}</strong> · {price(first.quote.price, first.currency)}</p>
        <p>{changeFormat.format(first.quote.dailyChangePercent)}% daily · {delayLabel(first)}</p>
        <p>Synthetic market data</p>
      </>}
    </section>
  );
}

function PriceChart({ instrument }: { instrument: InvestmentInstrument }) {
  const { history, symbol, currency } = instrument;
  const closes = history.flatMap(({ close }) => close === null ? [] : [close]);
  if (!closes.length) return <EmptyState message="No historical closing prices." />;

  const first = Date.parse(history[0].date);
  const last = Date.parse(history[history.length - 1].date);
  const low = Math.floor(Math.min(...closes));
  const high = Math.max(low + 1, Math.ceil(Math.max(...closes)));
  const points = history.map(({ date, close }) => close === null ? null : {
    x: first === last ? 180 : 6 + 348 * (Date.parse(date) - first) / (last - first),
    y: 114 - 108 * (close - low) / (high - low),
  });
  const range = historyDate.formatRange(new Date(first), new Date(last));
  const readings = history.map(({ date, close }) =>
    `${historyDate.format(new Date(date))}: ${close === null ? 'missing' : price(close, currency)}`).join('; ');

  return (
    <div className="investments__chart" role="img"
      aria-label={`${symbol} closing price history in ${currency}, ${range}. ${readings}`}>
      <div className="investments__axis" aria-hidden="true">
        <span>{price(high, currency)}</span>
        <span>{price(low, currency)}</span>
      </div>
      <svg viewBox="0 0 360 120" preserveAspectRatio="none" aria-hidden="true">
        {points.map((point, index) => {
          if (!point) return null;
          const previous = points[index - 1];
          return <g key={history[index].date}>
            {previous && <line x1={previous.x} y1={previous.y} x2={point.x} y2={point.y}
              stroke="currentColor" strokeWidth="2" vectorEffect="non-scaling-stroke" />}
            <circle cx={point.x} cy={point.y} r="3.5" fill="currentColor" />
          </g>;
        })}
      </svg>
      <p className="investments__range" aria-hidden="true">
        {range}{history.some(({ close }) => close === null) && ' · Gaps indicate missing quotes'}
      </p>
    </div>
  );
}

function PriceHistory({ instrument }: { instrument: InvestmentInstrument }) {
  return (
    <section className="dashboard-panel investments__card" aria-label={`${instrument.symbol} price history`}>
      <h2>{instrument.symbol} price history</h2>
      <p className="investments__price">{price(instrument.quote.price, instrument.currency)}</p>
      <p>Daily change {dailyChange(instrument)}</p>
      <PriceChart instrument={instrument} />
    </section>
  );
}

function InstrumentDetail({ instrument }: { instrument: InvestmentInstrument }) {
  return (
    <section className="dashboard-panel investments__card" aria-label="Instrument detail">
      <h2>{instrument.name}</h2>
      <dl className="investments__detail">
        <dt>Instrument</dt><dd>{instrument.kind === 'etf' ? 'ETF' : 'Equity'}</dd>
        <dt>Currency</dt><dd>{instrument.currency}</dd>
        <dt>Market status</dt><dd>{marketStatus(instrument)}</dd>
        <dt>Quote time</dt><dd><QuoteTime value={instrument.quote.quotedAt} /></dd>
        <dt>Feed delay</dt><dd>{delayLabel(instrument)}</dd>
      </dl>
    </section>
  );
}

export function InvestmentsPage({
  investments, subview, onSelectSubview, selectedSymbol, onSelectInstrument,
}: {
  investments: InvestmentView;
  subview: InvestmentSubview;
  onSelectSubview: (subview: InvestmentSubview) => void;
  selectedSymbol?: string;
  onSelectInstrument: (symbol: string) => void;
}) {
  const instruments = investments.snapshot?.instruments ?? [];
  const selected = instruments.find(instrument => instrument.symbol === selectedSymbol) ?? instruments[0];
  const rowId = useId();
  const heading = useRef<HTMLHeadingElement>(null);
  const focusDetail = useRef(false);

  useEffect(() => {
    if (subview === 'history' && focusDetail.current) {
      focusDetail.current = false;
      heading.current?.focus();
    }
  }, [subview]);

  const watchlist = selected && (
    <div className="investments__grid">
      <section className="dashboard-panel investments__card" aria-label="Market watchlist">
        <h2>Watchlist</h2>
        <ul className="investments__list">
          {instruments.map(instrument => (
            <li key={instrument.symbol}>
              <button type="button" aria-label={`View ${instrument.symbol} history`}
                aria-describedby={`${rowId}-${instrument.symbol}-name ${rowId}-${instrument.symbol}-quote`} onClick={() => {
                focusDetail.current = true;
                onSelectInstrument(instrument.symbol);
              }}>
                <span><strong>{instrument.symbol}</strong>
                  <span id={`${rowId}-${instrument.symbol}-name`}>{instrument.name}</span>
                </span>
                <span id={`${rowId}-${instrument.symbol}-quote`}>
                  <strong>{price(instrument.quote.price, instrument.currency)}</strong>
                  <span>Daily {dailyChange(instrument)}</span>
                </span>
              </button>
              <p>{marketStatus(instrument)} · {delayLabel(instrument)} · <QuoteTime value={instrument.quote.quotedAt} /></p>
            </li>
          ))}
        </ul>
      </section>
      <PriceHistory instrument={selected} />
    </div>
  );
  const history = selected && (
    <div className="investments__grid">
      <PriceHistory instrument={selected} />
      <InstrumentDetail instrument={selected} />
    </div>
  );

  return (
    <SubviewNavigation
      heading={<div><p className="investments__source">Synthetic market data</p>
        <h1 ref={heading} tabIndex={-1}>{subview === 'history' && selected ? selected.symbol : 'Market watch'}</h1>
      </div>}
      label="Investments views"
      activeId={subview}
      onSelect={onSelectSubview}
      feedback={<InvestmentStatus investments={investments} />}
      views={[
        { id: 'watchlist', label: 'Watchlist', content: watchlist },
        { id: 'history', label: 'History', content: history },
      ]}
    />
  );
}
