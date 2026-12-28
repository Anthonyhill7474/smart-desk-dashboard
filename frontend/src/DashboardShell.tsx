import type { ReactNode } from 'react';
import './dashboard.css';

export function DashboardShell({ children }: { children: ReactNode }) {
  return (
    <div className={import.meta.env.DEV ? 'dashboard dashboard--preview' : 'dashboard'}>
      <nav className="dashboard__nav" aria-label="Dashboard">
        <a href="#dashboard-page" aria-current="page">Home</a>
      </nav>
      <main id="dashboard-page" className="dashboard__page" tabIndex={-1}>
        {children}
      </main>
    </div>
  );
}
