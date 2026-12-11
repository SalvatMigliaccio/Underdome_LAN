import type { MouseEvent, ReactNode } from 'react';
import { UnderdomeLogo } from './UnderdomeLogo';
import { cx } from './cx';

export interface PanelNavTab {
  id: string;
  label: string;
  href?: string;
  badge?: number;
  badgeLabel?: string;
}

export interface PanelHeaderProps {
  title: string;
  logoAlt?: string;
  tabs: readonly PanelNavTab[];
  activeTabId: string;
  onSelectTab: (tabId: string) => void;
  navLabel: string;
  rightSlot?: ReactNode;
  className?: string;
}

export function PanelHeader({
  title,
  logoAlt,
  tabs,
  activeTabId,
  onSelectTab,
  navLabel,
  rightSlot,
  className,
}: PanelHeaderProps) {
  const handleLinkClick = (event: MouseEvent<HTMLAnchorElement>, tabId: string) => {
    event.preventDefault();
    onSelectTab(tabId);
  };

  return (
    <header className={cx('ud-panel-header', className)}>
      <div className="ud-panel-header__brand">
        <UnderdomeLogo variant="panel" alt={logoAlt} />
        <span className="ud-panel-header__title">{title}</span>
      </div>

      <nav className="ud-panel-header__nav" aria-label={navLabel}>
        {tabs.map((tab) => {
          const isActive = tab.id === activeTabId;
          const tabClassName = cx(
            'ud-panel-header__tab',
            isActive && 'ud-panel-header__tab--active',
          );
          const badgeElement =
            tab.badge !== undefined && tab.badge > 0 ? (
              <span className="ud-panel-header__badge" aria-label={tab.badgeLabel}>
                {tab.badge}
              </span>
            ) : null;

          if (tab.href !== undefined) {
            return (
              <a
                key={tab.id}
                href={tab.href}
                className={tabClassName}
                aria-current={isActive ? 'page' : undefined}
                onClick={(event) => {
                  handleLinkClick(event, tab.id);
                }}
              >
                <span>{tab.label}</span>
                {badgeElement}
              </a>
            );
          }

          return (
            <button
              key={tab.id}
              type="button"
              className={tabClassName}
              aria-current={isActive ? 'page' : undefined}
              onClick={() => {
                onSelectTab(tab.id);
              }}
            >
              <span>{tab.label}</span>
              {badgeElement}
            </button>
          );
        })}
      </nav>

      {rightSlot !== undefined ? <div className="ud-panel-header__right">{rightSlot}</div> : null}
    </header>
  );
}
