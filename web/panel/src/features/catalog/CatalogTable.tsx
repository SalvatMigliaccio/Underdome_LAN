// Tabella catalogo fedele a GestoreCatalogo.dc.html (piano 026; PN-10, PN-14, PN-15, PN-16, NF-09).

import {
  Button,
  DataTable,
  IconArrowDown,
  IconArrowUp,
  IconEdit,
  IconTrash,
  StatusBadge,
} from '@underdome/design-system';
import type { PanelCatalogItemView } from '../../api/types';
import { it } from '../../i18n/it';
import { normalizeCatalogKind, normalizeCatalogLauncher } from './catalogApi';
import { formatAssignedStations } from './stationRangeFormat';

export interface CatalogTableProps {
  items: readonly PanelCatalogItemView[];
  stationsById: ReadonlyMap<string, number>;
  isAdmin: boolean;
  canReorder: boolean;
  reordering: boolean;
  onMoveUp: (itemId: string) => void;
  onMoveDown: (itemId: string) => void;
  onEdit: (item: PanelCatalogItemView) => void;
  onEditStations: (item: PanelCatalogItemView) => void;
  onDelete: (item: PanelCatalogItemView) => void;
}

export function CatalogTable({
  items,
  stationsById,
  isAdmin,
  canReorder,
  reordering,
  onMoveUp,
  onMoveDown,
  onEdit,
  onEditStations,
  onDelete,
}: CatalogTableProps) {
  return (
    <DataTable caption={it.catalog.tableCaption} captionHidden className="catalog-table">
      <thead>
        <tr>
          <th scope="col">{it.catalog.colOrder}</th>
          <th scope="col">{it.catalog.colCover}</th>
          <th scope="col">{it.catalog.colName}</th>
          <th scope="col">{it.catalog.colKind}</th>
          <th scope="col">{it.catalog.colLauncher}</th>
          <th scope="col">{it.catalog.colStations}</th>
          <th scope="col">{it.catalog.colInstalled}</th>
          {isAdmin ? <th scope="col">{it.catalog.colActions}</th> : null}
        </tr>
      </thead>
      <tbody>
        {items.map((item, index) => {
          const kind = normalizeCatalogKind(item.kind);
          const launcher = normalizeCatalogLauncher(item.launcher);
          const stationsRange = formatAssignedStations(
            item.stationIds,
            stationsById,
            it.catalog.stationsNone,
          );
          const installedText = it.catalog.installedRatio(
            item.installedCount,
            item.stationIds.length,
          );
          const kindTone = kind === 'Game' ? 'phosphor' : kind === 'Launcher' ? 'accent' : 'muted';

          return (
            <tr key={item.id}>
              <td className="catalog-cell-order">
                <div className="catalog-order">
                  <span className="catalog-order__num">{String(index + 1)}</span>
                  {isAdmin && canReorder ? (
                    <div className="catalog-order__controls">
                      <button
                        type="button"
                        className="catalog-icon-btn"
                        aria-label={it.catalog.actions.moveUp(item.name)}
                        disabled={reordering || index === 0}
                        onClick={() => {
                          onMoveUp(item.id);
                        }}
                      >
                        <IconArrowUp size={18} />
                      </button>
                      <button
                        type="button"
                        className="catalog-icon-btn"
                        aria-label={it.catalog.actions.moveDown(item.name)}
                        disabled={reordering || index === items.length - 1}
                        onClick={() => {
                          onMoveDown(item.id);
                        }}
                      >
                        <IconArrowDown size={18} />
                      </button>
                    </div>
                  ) : null}
                </div>
              </td>

              <td className="catalog-cell-cover">
                {item.coverSha256 !== null ? (
                  <div className="catalog-thumb">
                    <img
                      src={`/api/media/${item.coverSha256}`}
                      alt={it.catalog.coverAlt(item.name)}
                      className="catalog-thumb__img"
                    />
                  </div>
                ) : (
                  <div
                    className="catalog-thumb catalog-thumb--placeholder"
                    aria-label={it.catalog.coverPlaceholderLabel}
                  >
                    <svg
                      width="24"
                      height="24"
                      viewBox="0 0 24 24"
                      fill="none"
                      stroke="currentColor"
                      strokeWidth="1.6"
                      strokeLinecap="round"
                      strokeLinejoin="round"
                      aria-hidden="true"
                    >
                      <rect x="3" y="5" width="18" height="14" rx="2" />
                      <circle cx="8.5" cy="10" r="1.5" />
                      <path d="M21 16l-5-5-4 4-2-2-5 5" />
                    </svg>
                  </div>
                )}
              </td>

              <td className="catalog-cell-name">
                <div className="catalog-item-name">{item.name}</div>
                {item.description.length > 0 ? (
                  <div className="catalog-item-desc">{item.description}</div>
                ) : null}
              </td>

              <td>
                <StatusBadge label={it.catalog.kindLabels[kind]} tone={kindTone} />
              </td>

              <td className="catalog-cell-muted">{it.catalog.launcherLabels[launcher]}</td>

              <td className="catalog-cell-mono">{stationsRange}</td>

              <td className="catalog-cell-mono">{installedText}</td>

              {isAdmin ? (
                <td className="catalog-cell-actions">
                  <div className="catalog-row-actions">
                    <Button
                      type="button"
                      variant="secondary"
                      size="sm"
                      onClick={() => {
                        onEdit(item);
                      }}
                    >
                      <IconEdit size={16} />
                      <span>{it.catalog.actions.edit}</span>
                    </Button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="sm"
                      onClick={() => {
                        onEditStations(item);
                      }}
                    >
                      {it.catalog.actions.stations}
                    </Button>
                    <Button
                      type="button"
                      variant="danger"
                      size="sm"
                      onClick={() => {
                        onDelete(item);
                      }}
                    >
                      <IconTrash size={16} />
                      <span>{it.catalog.actions.delete}</span>
                    </Button>
                  </div>
                </td>
              ) : null}
            </tr>
          );
        })}
      </tbody>
    </DataTable>
  );
}
