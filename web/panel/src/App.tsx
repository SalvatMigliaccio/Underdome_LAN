import { Card, SectionHeading, UnderdomeLogo } from '@underdome/design-system';
import { useCallback, useEffect, useState } from 'react';
import './App.css';
import type { PanelHubConnection } from './api/panelHub';
import { PanelShell } from './components/PanelShell';
import type { PanelTabId } from './components/PanelShell';
import { LoginScreen } from './features/auth/LoginScreen';
import { StationsPage } from './features/stations/StationsPage';
import { it } from './i18n/it';
import { AuthProvider } from './state/AuthContext';
import { RealtimeProvider } from './state/RealtimeContext';
import { useAuth } from './state/useAuth';

export interface AppProps {
  connectionFactory?: () => PanelHubConnection;
}

const VALID_TABS: readonly PanelTabId[] = ['postazioni', 'catalogo', 'cassa', 'impostazioni'];

function parseTabFromLocation(): PanelTabId {
  if (typeof window === 'undefined') {
    return 'postazioni';
  }
  const rawHash = window.location.hash.replace(/^#\/?/, '').toLowerCase();
  for (const tab of VALID_TABS) {
    if (rawHash === tab || rawHash.startsWith(`${tab}/`)) {
      return tab;
    }
  }
  const rawPath = window.location.pathname.replace(/^\/+/, '').toLowerCase();
  for (const tab of VALID_TABS) {
    if (rawPath === tab || rawPath.startsWith(`${tab}/`)) {
      return tab;
    }
  }
  return 'postazioni';
}

function PanelTabPlaceholder({ tab }: { tab: PanelTabId }) {
  const copy = it.placeholders[tab];
  return (
    <Card border="standard" topBarTone="accent" padded className="app-placeholder">
      <SectionHeading level="h1">{copy.title}</SectionHeading>
      <p className="app-placeholder__description">{copy.description}</p>
    </Card>
  );
}

function PanelWorkspace() {
  const { status } = useAuth();
  const [activeTab, setActiveTab] = useState<PanelTabId>(() => parseTabFromLocation());
  const [stationsBadge, setStationsBadge] = useState<number>(0);

  useEffect(() => {
    const handleHashChange = () => {
      setActiveTab(parseTabFromLocation());
    };
    window.addEventListener('hashchange', handleHashChange);
    return () => {
      window.removeEventListener('hashchange', handleHashChange);
    };
  }, []);

  const handleSelectTab = useCallback((tab: PanelTabId) => {
    setActiveTab(tab);
    const nextHash = `#/${tab}`;
    if (window.location.hash !== nextHash) {
      window.location.hash = nextHash;
    }
  }, []);

  if (status === 'loading') {
    return (
      <main className="app-loading" role="status" aria-live="polite">
        <UnderdomeLogo variant="login" alt={it.logoAlt} />
        <h1 className="app-loading__title">{it.appTitle}</h1>
        <p className="app-loading__subtitle">{it.login.loadingSession}</p>
      </main>
    );
  }

  if (status === 'unauthenticated') {
    return <LoginScreen />;
  }

  return (
    <PanelShell activeTab={activeTab} onSelectTab={handleSelectTab} stationsBadge={stationsBadge}>
      {activeTab === 'postazioni' ? (
        <StationsPage onNavigateTab={handleSelectTab} onBadgeCountChange={setStationsBadge} />
      ) : (
        <PanelTabPlaceholder tab={activeTab} />
      )}
    </PanelShell>
  );
}

export function App({ connectionFactory }: AppProps = {}) {
  return (
    <AuthProvider>
      <RealtimeProvider connectionFactory={connectionFactory}>
        <PanelWorkspace />
      </RealtimeProvider>
    </AuthProvider>
  );
}
