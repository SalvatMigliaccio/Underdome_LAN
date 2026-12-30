// Home della postazione (mockup Main, piano 062): barra con tempo e importo, card dei giochi, riquadri di launcher
// e app, legenda, avvio per id, menu sessione (Q100). Q99 = A: A sulla card avvia direttamente il gioco.
// Req: FE-02, FE-12, FE-05, FE-06, FE-09, FE-10, FE-11, TR-07, TR-05, AG-07, PN-05, FE-04, NF-10
import { HazardStripe } from '@underdome/design-system';
import { useCallback, useMemo, useRef, useState } from 'react';
import type { SessionTick, ShellCatalogItem, StationSnapshot } from '../../bridge/protocol';
import type { RequestOutcome } from '../../bridge/shellBridge';
import type { ShellActions } from '../../bridge/useShellState';
import { errorText, it } from '../../i18n/it';
import { useNavAction } from '../../navigation/hooks';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { ControllerLegend } from '../../ui/ControllerLegend';
import { Notice } from '../../ui/Notice';
import { useNotice } from '../../ui/useNotice';
import { usePrefersReducedMotion } from '../../ui/usePrefersReducedMotion';
import { AppTile } from './AppTile';
import { catalogSections, cardNumber, type CatalogSection } from './catalogSections';
import { GameCard } from './GameCard';
import { mediaUrl } from './mediaUrl';
import { SessionMenu } from './SessionMenu';
import { TopBar } from './TopBar';
import './HomeScreen.css';

const t = it.home;

type MenuState = 'closed' | 'open' | 'confirmEnd';

export interface HomeScreenProps {
  snapshot: StationSnapshot;
  tick: SessionTick | null;
  mediaBaseUrl: string | null;
  actions: Pick<ShellActions, 'launchItem' | 'callStaff' | 'endSession'>;
  /** Voce `Game` accettata dall'agente: si apre lo stato dell'avvio (063). */
  onGameLaunched: (item: ShellCatalogItem) => void;
}

function sectionTitle(section: CatalogSection): string {
  if (section.key === 'games') return t.gamesSection;
  if (section.key === 'apps') return t.appsSection;
  return section.row.toUpperCase();
}

export function HomeScreen({
  snapshot,
  tick,
  mediaBaseUrl,
  actions,
  onGameLaunched,
}: HomeScreenProps) {
  const { notice, showNotice } = useNotice();
  const reducedMotion = usePrefersReducedMotion();
  const sections = useMemo(() => catalogSections(snapshot.catalog), [snapshot.catalog]);
  const [activeSection, setActiveSection] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);
  const launching = useRef(false);
  const [menu, setMenu] = useState<MenuState>('closed');
  const [staffBusy, setStaffBusy] = useState(false);
  const mainRef = useRef<HTMLElement>(null);

  const openMenu = useCallback(() => {
    setMenu('open');
  }, []);
  // Start, oppure Esc dalla Home (nessun "indietro" a questo livello: il 059 lo passa a `menu`).
  useNavAction('menu', openMenu);

  const failed = (result: RequestOutcome) => {
    showNotice('error', errorText(result.errorCode));
  };

  const launch = (item: ShellCatalogItem) => {
    if (launching.current) {
      return;
    }
    launching.current = true;
    setBusyId(item.id);
    void actions
      .launchItem(item.id)
      .then((result) => {
        if (result.outcome !== 'Accepted') {
          failed(result);
        } else if (item.kind === 'Game') {
          onGameLaunched(item);
        } else {
          showNotice('ok', t.opening(item.name));
        }
      })
      .finally(() => {
        launching.current = false;
        setBusyId(null);
      });
  };

  const callStaff = () => {
    if (staffBusy) {
      return;
    }
    setStaffBusy(true);
    void actions
      .callStaff()
      .then((result) => {
        // Il menu si chiude, così l'avviso resta visibile sopra la Home.
        setMenu('closed');
        if (result.outcome === 'Accepted') {
          showNotice('ok', t.staffCalled);
        } else {
          failed(result);
        }
      })
      .finally(() => {
        setStaffBusy(false);
      });
  };

  const endSession = () => {
    setMenu('closed');
    void actions.endSession().then((result) => {
      if (result.outcome !== 'Accepted') {
        failed(result);
      }
    });
  };

  const goToSection = (key: string) => {
    const index = sections.findIndex((s) => s.key === key);
    mainRef.current
      ?.querySelector<HTMLButtonElement>(`[data-section-index="${String(index)}"] button`)
      ?.focus();
  };

  const firstSection = sections[0]?.key;
  const gamesActive = activeSection === 'games';

  return (
    <div className="home">
      <TopBar
        stationNumber={snapshot.stationNumber}
        sections={sections.map((s) => ({ key: s.key, title: sectionTitle(s) }))}
        activeSection={activeSection}
        onSectionClick={goToSection}
        tick={tick}
        rateCentsPerHour={snapshot.rateCentsPerHour}
        serverOnline={snapshot.serverOnline}
      />
      <HazardStripe size="lg" />

      <main ref={mainRef} className="home__main">
        {sections.length === 0 && <div className="home__empty">{t.emptyCatalog}</div>}
        {sections.map((section, index) =>
          section.kind === 'games' ? (
            <section key={section.key} className="home__section" data-section-index={index}>
              <h1 className="home__title">{t.title}</h1>
              <div className="home__grid">
                {section.items.map((item, i) => (
                  <GameCard
                    key={item.id}
                    item={item}
                    number={cardNumber(i)}
                    section={section.key}
                    coverUrl={mediaUrl(mediaBaseUrl, item.coverFileName)}
                    initialFocus={firstSection === section.key && i === 0}
                    busy={busyId === item.id}
                    dimmed={gamesActive}
                    reducedMotion={reducedMotion}
                    onConfirm={() => {
                      launch(item);
                    }}
                    onFocusSection={setActiveSection}
                  />
                ))}
              </div>
            </section>
          ) : (
            <section key={section.key} className="home__section" data-section-index={index}>
              <h2 className="home__subtitle">{sectionTitle(section)}</h2>
              <div className="home__tiles">
                {section.items.map((item, i) => (
                  <AppTile
                    key={item.id}
                    item={item}
                    section={section.key}
                    logoUrl={mediaUrl(mediaBaseUrl, item.logoFileName)}
                    initialFocus={firstSection === section.key && i === 0}
                    busy={busyId === item.id}
                    onConfirm={() => {
                      launch(item);
                    }}
                    onFocusSection={setActiveSection}
                  />
                ))}
              </div>
            </section>
          ),
        )}
      </main>

      <ControllerLegend
        items={[
          { glyph: 'A', label: t.legendPlay },
          { glyph: 'B', label: t.legendBack },
          { glyph: 'LB RB', label: t.legendSections },
          { glyph: 'START', label: t.legendMenu, onClick: openMenu },
        ]}
        aside={t.legendAside}
      />
      <Notice notice={notice} />

      {menu !== 'closed' && (
        <SessionMenu
          stationNumber={snapshot.stationNumber}
          tick={tick}
          busy={staffBusy}
          onClose={() => {
            setMenu('closed');
          }}
          onCallStaff={callStaff}
          onEndSession={() => {
            setMenu('confirmEnd');
          }}
        />
      )}
      {menu === 'confirmEnd' && (
        <ConfirmDialog
          id="end-session-confirm"
          title={it.sessionMenu.endConfirmTitle}
          text={it.sessionMenu.endConfirmText}
          tone="danger"
          onConfirm={endSession}
          onCancel={() => {
            setMenu('open');
          }}
        />
      )}
    </div>
  );
}
