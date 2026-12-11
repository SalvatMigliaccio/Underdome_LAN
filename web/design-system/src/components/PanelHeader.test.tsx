import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { PanelHeader, type PanelNavTab } from '../index';

const tabs: readonly PanelNavTab[] = [
  { id: 'stations', label: 'POSTAZIONI', badge: 2, badgeLabel: '2 richieste in attesa' },
  { id: 'catalog', label: 'CATALOGO' },
  { id: 'cash', label: 'CASSA', href: '#/cassa' },
  { id: 'settings', label: 'IMPOSTAZIONI' },
];

describe('PN-15 / PN-16 PanelHeader', () => {
  it('renderizza logo, titolo, nav con tab attiva marcata aria-current="page" e badge', async () => {
    const user = userEvent.setup();
    const onSelectTab = vi.fn();

    render(
      <PanelHeader
        title="PANNELLO GESTIONE"
        navLabel="Sezioni del pannello"
        tabs={tabs}
        activeTabId="stations"
        onSelectTab={onSelectTab}
        rightSlot={<span>Operatore: Max · 18:42</span>}
      />,
    );

    expect(screen.getByRole('img', { name: "Underdome Gamer's Vault" })).toHaveClass(
      'ud-logo--panel',
    );
    expect(screen.getByText('PANNELLO GESTIONE')).toBeInTheDocument();
    expect(screen.getByText('Operatore: Max · 18:42')).toBeInTheDocument();

    const nav = screen.getByRole('navigation', { name: 'Sezioni del pannello' });
    expect(nav.tagName).toBe('NAV');

    const activeTab = screen.getByRole('button', { name: /^POSTAZIONI/i });
    expect(activeTab).toHaveAttribute('aria-current', 'page');
    expect(activeTab).toHaveClass('ud-panel-header__tab', 'ud-panel-header__tab--active');
    expect(screen.getByLabelText('2 richieste in attesa')).toHaveTextContent('2');

    const catalogTab = screen.getByRole('button', { name: 'CATALOGO' });
    expect(catalogTab).not.toHaveAttribute('aria-current');

    await user.click(catalogTab);
    expect(onSelectTab).toHaveBeenCalledWith('catalog');

    const cashLink = screen.getByRole('link', { name: 'CASSA' });
    await user.click(cashLink);
    expect(onSelectTab).toHaveBeenCalledWith('cash');
  });
});
