// Scheda CATALOGO: elenco giochi/launcher/app, filtri, ordinamento, modale aggiungi/modifica, assegnazioni e upload media (piano 026; PN-10, FE-11, PN-14, PN-15, PN-16, NF-09, NF-10).

import { Button, Card, Modal, SectionHeading, TextInput } from '@underdome/design-system';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { apiClient, backgroundApiClient } from '../../api/client';
import type { CatalogItemKindName, PanelCatalogItemView, PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { useAuth } from '../../state/useAuth';
import { useRealtime } from '../../state/useRealtime';
import { listStations } from '../stations/stationsApi';
import {
  assignStations,
  deleteCatalogItem,
  getCatalog,
  normalizeCatalogKind,
  reorderCatalog,
} from './catalogApi';
import { CatalogItemModal } from './CatalogItemModal';
import './CatalogPage.css';
import { CatalogTable } from './CatalogTable';

type CategoryFilter = 'All' | CatalogItemKindName;

interface ToastState {
  tone: 'info' | 'error';
  message: string;
}

const CATEGORY_FILTERS: readonly { value: CategoryFilter; label: string }[] = [
  { value: 'All', label: it.catalog.filterAll },
  { value: 'Game', label: it.catalog.filterGames },
  { value: 'Launcher', label: it.catalog.filterLaunchers },
  { value: 'App', label: it.catalog.filterApps },
];

function padStation(num: number): string {
  return String(num).padStart(2, '0');
}

export function CatalogPage() {
  const { operator } = useAuth();
  const { subscribe, onReconnected } = useRealtime();
  const isAdmin = operator?.role === 'Admin';

  const [items, setItems] = useState<PanelCatalogItemView[]>([]);
  const [stations, setStations] = useState<PanelStationView[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);

  const [searchQuery, setSearchQuery] = useState('');
  const [categoryFilter, setCategoryFilter] = useState<CategoryFilter>('All');

  const [modalOpen, setModalOpen] = useState(false);
  const [editingItem, setEditingItem] = useState<PanelCatalogItemView | null>(null);

  const [stationsModalItem, setStationsModalItem] = useState<PanelCatalogItemView | null>(null);
  const [stationsDraft, setStationsDraft] = useState<Set<string>>(() => new Set());
  const [savingStations, setSavingStations] = useState(false);
  const [stationsModalError, setStationsModalError] = useState<string | null>(null);

  const [deletingItem, setDeletingItem] = useState<PanelCatalogItemView | null>(null);
  const [deletingBusy, setDeletingBusy] = useState(false);

  const [reordering, setReordering] = useState(false);
  const [toast, setToast] = useState<ToastState | null>(null);

  // background: true per i refetch automatici (CatalogUpdated, riconnessione; piano 032, SC-14).
  const loadData = useCallback(
    async (showSpinner: boolean, options: { background?: boolean } = {}) => {
      const client = options.background === true ? backgroundApiClient : apiClient;
      if (showSpinner) {
        setLoading(true);
      }
      try {
        const [catalogRes, stationsRes] = await Promise.all([
          getCatalog(client),
          listStations(client).catch(() => null),
        ]);
        setItems(catalogRes.items);
        if (stationsRes !== null) {
          setStations(stationsRes);
        }
        setLoadError(null);
      } catch (err: unknown) {
        setLoadError(err instanceof ApiError ? err.message : it.catalog.loadError);
      } finally {
        if (showSpinner) {
          setLoading(false);
        }
      }
    },
    [],
  );

  useEffect(() => {
    let cancelled = false;
    void Promise.all([getCatalog(), listStations().catch(() => null)])
      .then(([catalogRes, stationsRes]) => {
        if (cancelled) {
          return;
        }
        setItems(catalogRes.items);
        if (stationsRes !== null) {
          setStations(stationsRes);
        }
        setLoadError(null);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (cancelled) {
          return;
        }
        setLoadError(err instanceof ApiError ? err.message : it.catalog.loadError);
        setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    const unsubCatalog = subscribe('CatalogUpdated', () => {
      void loadData(false, { background: true });
    });
    const unsubReconnect = onReconnected(() => {
      void loadData(false, { background: true });
    });
    return () => {
      unsubCatalog();
      unsubReconnect();
    };
  }, [subscribe, onReconnected, loadData]);

  const stationsById = useMemo(() => {
    const map = new Map<string, number>();
    for (const station of stations) {
      map.set(station.id, station.number);
    }
    return map;
  }, [stations]);

  const sortedStations = useMemo(
    () => [...stations].sort((a, b) => a.number - b.number),
    [stations],
  );

  const counts = useMemo(() => {
    let games = 0;
    let others = 0;
    for (const item of items) {
      if (normalizeCatalogKind(item.kind) === 'Game') {
        games += 1;
      } else {
        others += 1;
      }
    }
    return { games, others };
  }, [items]);

  const trimmedQuery = searchQuery.trim().toLowerCase();
  const hasActiveFilter = categoryFilter !== 'All' || trimmedQuery.length > 0;

  const filteredItems = useMemo(() => {
    return items.filter((item) => {
      if (categoryFilter !== 'All' && normalizeCatalogKind(item.kind) !== categoryFilter) {
        return false;
      }
      if (trimmedQuery.length > 0) {
        const hayName = item.name.toLowerCase();
        const hayDesc = item.description.toLowerCase();
        return hayName.includes(trimmedQuery) || hayDesc.includes(trimmedQuery);
      }
      return true;
    });
  }, [items, categoryFilter, trimmedQuery]);

  const handleOpenCreate = () => {
    setEditingItem(null);
    setModalOpen(true);
  };

  const handleOpenEdit = (item: PanelCatalogItemView) => {
    setEditingItem(item);
    setModalOpen(true);
  };

  const handleCloseItemModal = () => {
    setModalOpen(false);
    setEditingItem(null);
  };

  const handleItemSaved = (saved: PanelCatalogItemView, isEdit: boolean) => {
    setItems((prev) => {
      if (isEdit) {
        return prev.map((existing) => (existing.id === saved.id ? saved : existing));
      }
      return [...prev, saved];
    });
    setModalOpen(false);
    setEditingItem(null);
    setToast({
      tone: 'info',
      message: isEdit
        ? it.catalog.feedback.updated(saved.name)
        : it.catalog.feedback.created(saved.name),
    });
  };

  const handleMove = async (itemId: string, direction: -1 | 1) => {
    const index = items.findIndex((entry) => entry.id === itemId);
    const targetIndex = index + direction;
    if (index < 0 || targetIndex < 0 || targetIndex >= items.length) {
      return;
    }

    const nextItems = [...items];
    const current = nextItems[index];
    const target = nextItems[targetIndex];
    if (current === undefined || target === undefined) {
      return;
    }
    nextItems[index] = target;
    nextItems[targetIndex] = current;

    setReordering(true);
    setToast(null);
    try {
      await reorderCatalog(nextItems.map((entry) => entry.id));
      setItems(nextItems);
      setToast({ tone: 'info', message: it.catalog.feedback.reordered });
    } catch (err: unknown) {
      setToast({
        tone: 'error',
        message: err instanceof ApiError ? err.message : it.errors.generic,
      });
    } finally {
      setReordering(false);
    }
  };

  const handleOpenStationsModal = (item: PanelCatalogItemView) => {
    setStationsModalItem(item);
    setStationsDraft(new Set(item.stationIds));
    setStationsModalError(null);
  };

  const handleCloseStationsModal = () => {
    setStationsModalItem(null);
    setStationsModalError(null);
  };

  const handleToggleStationDraft = (stationId: string) => {
    setStationsDraft((prev) => {
      const next = new Set(prev);
      if (next.has(stationId)) {
        next.delete(stationId);
      } else {
        next.add(stationId);
      }
      return next;
    });
  };

  const handleSaveStations = async () => {
    if (stationsModalItem === null) {
      return;
    }
    setSavingStations(true);
    setStationsModalError(null);
    const orderedIds = sortedStations
      .filter((station) => stationsDraft.has(station.id))
      .map((station) => station.id);
    try {
      const updated = await assignStations(stationsModalItem.id, orderedIds);
      setItems((prev) => prev.map((existing) => (existing.id === updated.id ? updated : existing)));
      setToast({
        tone: 'info',
        message: it.catalog.feedback.assignmentsUpdated(updated.name),
      });
      setStationsModalItem(null);
    } catch (err: unknown) {
      setStationsModalError(err instanceof ApiError ? err.message : it.errors.generic);
    } finally {
      setSavingStations(false);
    }
  };

  const handleConfirmDelete = async () => {
    if (deletingItem === null) {
      return;
    }
    setDeletingBusy(true);
    setToast(null);
    const target = deletingItem;
    try {
      await deleteCatalogItem(target.id);
      setItems((prev) => prev.filter((existing) => existing.id !== target.id));
      setDeletingItem(null);
      setToast({ tone: 'info', message: it.catalog.feedback.deleted(target.name) });
    } catch (err: unknown) {
      setToast({
        tone: 'error',
        message: err instanceof ApiError ? err.message : it.errors.generic,
      });
    } finally {
      setDeletingBusy(false);
    }
  };

  return (
    <div className="catalog-page">
      <div className="catalog-page__header">
        <SectionHeading level="h1">
          {it.catalog.heading(counts.games, counts.others)}
        </SectionHeading>
        {isAdmin ? (
          <Button type="button" variant="primary" onClick={handleOpenCreate}>
            {it.catalog.addButton}
          </Button>
        ) : null}
      </div>

      {!isAdmin ? (
        <div className="catalog-readonly-notice" role="status">
          {it.catalog.readOnlyNotice}
        </div>
      ) : null}

      {toast !== null ? (
        <div
          className={`catalog-toast catalog-toast--${toast.tone}`}
          role={toast.tone === 'error' ? 'alert' : 'status'}
        >
          <span>{toast.message}</span>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            onClick={() => {
              setToast(null);
            }}
          >
            {it.catalog.dismiss}
          </Button>
        </div>
      ) : null}

      <div className="catalog-toolbar">
        <div className="catalog-search">
          <TextInput
            type="search"
            value={searchQuery}
            aria-label={it.catalog.searchLabel}
            placeholder={it.catalog.searchPlaceholder}
            onChange={(e) => {
              setSearchQuery(e.target.value);
            }}
          />
        </div>

        <div className="catalog-filters" role="group" aria-label={it.catalog.filtersLabel}>
          {CATEGORY_FILTERS.map((filter) => {
            const active = categoryFilter === filter.value;
            return (
              <button
                key={filter.value}
                type="button"
                className={`catalog-filter-btn${active ? ' catalog-filter-btn--active' : ''}`}
                aria-pressed={active}
                onClick={() => {
                  setCategoryFilter(filter.value);
                }}
              >
                {filter.label}
              </button>
            );
          })}
        </div>
      </div>

      {loading ? (
        <Card padded className="catalog-state">
          <p className="catalog-state__text" role="status">
            {it.catalog.loading}
          </p>
        </Card>
      ) : loadError !== null ? (
        <Card padded border="hazard" className="catalog-state">
          <p className="catalog-state__error" role="alert">
            {loadError}
          </p>
          <Button
            type="button"
            variant="secondary"
            onClick={() => {
              void loadData(true);
            }}
          >
            {it.catalog.retry}
          </Button>
        </Card>
      ) : items.length === 0 ? (
        <Card padded className="catalog-state">
          <p className="catalog-state__text">{it.catalog.empty}</p>
        </Card>
      ) : filteredItems.length === 0 ? (
        <Card padded className="catalog-state">
          <p className="catalog-state__text">{it.catalog.emptyFiltered}</p>
        </Card>
      ) : (
        <CatalogTable
          items={filteredItems}
          stationsById={stationsById}
          isAdmin={isAdmin}
          canReorder={!hasActiveFilter}
          reordering={reordering}
          onMoveUp={(id) => {
            void handleMove(id, -1);
          }}
          onMoveDown={(id) => {
            void handleMove(id, 1);
          }}
          onEdit={handleOpenEdit}
          onEditStations={handleOpenStationsModal}
          onDelete={(item) => {
            setDeletingItem(item);
          }}
        />
      )}

      {modalOpen && isAdmin ? (
        <CatalogItemModal
          key={editingItem?.id ?? 'new'}
          open={modalOpen}
          item={editingItem}
          stations={stations}
          onClose={handleCloseItemModal}
          onSaved={handleItemSaved}
        />
      ) : null}

      {stationsModalItem !== null && isAdmin ? (
        <Modal
          open
          title={it.catalog.stationsModal.title(stationsModalItem.name)}
          closeLabel={it.catalog.modal.close}
          onClose={handleCloseStationsModal}
          size="md"
          footer={
            <>
              <Button
                type="button"
                variant="ghost"
                disabled={savingStations}
                onClick={handleCloseStationsModal}
              >
                {it.catalog.stationsModal.cancel}
              </Button>
              <Button
                type="button"
                variant="primary"
                disabled={savingStations}
                onClick={() => {
                  void handleSaveStations();
                }}
              >
                {savingStations ? it.catalog.stationsModal.saving : it.catalog.stationsModal.save}
              </Button>
            </>
          }
        >
          <div className="catalog-stations-modal">
            <p className="catalog-stations-modal__desc">{it.catalog.stationsModal.description}</p>
            {stationsModalError !== null ? (
              <div className="catalog-form__error" role="alert">
                {stationsModalError}
              </div>
            ) : null}

            {sortedStations.length > 0 ? (
              <div className="catalog-stations-picker__quick">
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  disabled={savingStations}
                  onClick={() => {
                    setStationsDraft(new Set(sortedStations.map((s) => s.id)));
                  }}
                >
                  {it.catalog.modal.stationsSelectAll}
                </Button>
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  disabled={savingStations}
                  onClick={() => {
                    setStationsDraft(new Set());
                  }}
                >
                  {it.catalog.modal.stationsSelectNone}
                </Button>
              </div>
            ) : null}

            {sortedStations.length === 0 ? (
              <p className="catalog-stations-picker__empty">{it.catalog.modal.stationsEmpty}</p>
            ) : (
              <div
                className="catalog-station-chips"
                role="group"
                aria-label={it.catalog.modal.stationsLabel}
              >
                {sortedStations.map((station) => {
                  const numLabel = padStation(station.number);
                  const selected = stationsDraft.has(station.id);
                  return (
                    <button
                      key={station.id}
                      type="button"
                      className={`catalog-station-chip${
                        selected ? ' catalog-station-chip--selected' : ''
                      }`}
                      aria-pressed={selected}
                      aria-label={it.catalog.modal.stationChipAria(numLabel, station.displayName)}
                      disabled={savingStations}
                      onClick={() => {
                        handleToggleStationDraft(station.id);
                      }}
                    >
                      {numLabel}
                    </button>
                  );
                })}
              </div>
            )}
          </div>
        </Modal>
      ) : null}

      {deletingItem !== null && isAdmin ? (
        <Modal
          open
          title={it.catalog.deleteModal.title}
          closeLabel={it.catalog.modal.close}
          onClose={() => {
            if (!deletingBusy) {
              setDeletingItem(null);
            }
          }}
          size="sm"
          footer={
            <>
              <Button
                type="button"
                variant="ghost"
                disabled={deletingBusy}
                onClick={() => {
                  setDeletingItem(null);
                }}
              >
                {it.catalog.deleteModal.cancel}
              </Button>
              <Button
                type="button"
                variant="danger"
                disabled={deletingBusy}
                onClick={() => {
                  void handleConfirmDelete();
                }}
              >
                {deletingBusy ? it.catalog.deleteModal.deleting : it.catalog.deleteModal.confirm}
              </Button>
            </>
          }
        >
          <p className="catalog-delete-body">{it.catalog.deleteModal.body(deletingItem.name)}</p>
        </Modal>
      ) : null}
    </div>
  );
}
