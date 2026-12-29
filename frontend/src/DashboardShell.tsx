import type { ReactNode } from 'react';
import type { DashboardPage } from './api';
import './dashboard.css';

export type DashboardPalette = 'paper' | 'carbon' | 'midnight';

type DashboardShellProps = {
  children: ReactNode;
  pages: DashboardPage[];
  activePageId?: string;
  navigationPending: boolean;
  onSelectPage: (pageId: string) => void;
  palette?: DashboardPalette;
};

export function DashboardShell({
  children, pages, activePageId, navigationPending, onSelectPage, palette = 'carbon',
}: DashboardShellProps) {
  return (
    <div className={import.meta.env.DEV ? 'dashboard dashboard--preview' : 'dashboard'} data-theme={palette}>
      <nav className="dashboard__nav" aria-label="Dashboard">
        {pages.map(({ id, label }) => (
          <button
            key={id}
            type="button"
            aria-current={id === activePageId ? 'page' : undefined}
            disabled={navigationPending}
            onClick={() => onSelectPage(id)}
          >
            {label}
          </button>
        ))}
      </nav>
      <main id="dashboard-page" className="dashboard__page" tabIndex={-1}>
        {children}
      </main>
    </div>
  );
}
