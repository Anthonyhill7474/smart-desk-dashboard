import type { ReactNode } from 'react';
import type { DashboardPage } from './api';
import './dashboard.css';

type DashboardShellProps = {
  children: ReactNode;
  pages: DashboardPage[];
  activePageId?: string;
  navigationPending: boolean;
  onSelectPage: (pageId: string) => void;
};

export function DashboardShell({
  children, pages, activePageId, navigationPending, onSelectPage,
}: DashboardShellProps) {
  return (
    <div className={import.meta.env.DEV ? 'dashboard dashboard--preview' : 'dashboard'}>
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
