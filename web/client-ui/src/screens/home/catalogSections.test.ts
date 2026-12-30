import { describe, expect, it } from 'vitest';
import type { ShellCatalogItem } from '../../bridge/protocol';
import { cardNumber, catalogSections } from './catalogSections';

const item = (
  id: string,
  row: string,
  kind: ShellCatalogItem['kind'] = 'Game',
): ShellCatalogItem => ({
  id,
  name: id,
  kind,
  launcher: 'Steam',
  description: '',
  coverFileName: null,
  logoFileName: null,
  row,
  sortOrder: 0,
});

describe('FE-02 / FE-09 sezioni della Home dal catalogo', () => {
  it('4 giochi, 5 app e 1 simulatore: tre sezioni in ordine, ordine ricevuto dentro le sezioni', () => {
    const catalog = [
      item('a1', 'apps', 'App'),
      item('g1', 'games'),
      item('s1', 'simulatori'),
      item('g2', 'games'),
      item('a2', 'apps', 'Launcher'),
      item('g3', 'games'),
      item('a3', 'apps'),
      item('a4', 'apps'),
      item('g4', 'games'),
      item('a5', 'apps'),
    ];
    const sections = catalogSections(catalog);
    expect(sections.map((s) => [s.key, s.kind, s.items.map((i) => i.id)])).toEqual([
      ['games', 'games', ['g1', 'g2', 'g3', 'g4']],
      ['apps', 'tiles', ['a1', 'a2', 'a3', 'a4', 'a5']],
      ['row:simulatori', 'tiles', ['s1']],
    ]);
    expect([0, 1, 2, 3].map(cardNumber)).toEqual(['01', '02', '03', '04']);
  });

  it('sezioni vuote non compaiono; catalogo vuoto -> nessuna sezione', () => {
    expect(catalogSections([item('a1', 'apps')]).map((s) => s.key)).toEqual(['apps']);
    expect(catalogSections([])).toEqual([]);
  });
});

describe('FE-02 / FE-09 righe riservate senza distinguere maiuscole e spazi', () => {
  it('"Games", " GAMES " e "Apps " finiscono in GIOCHI e LAUNCHER E APP, non in righe aggiuntive', () => {
    const catalog = [
      item('g1', 'Games'),
      item('a1', 'Apps ', 'App'),
      item('g2', ' GAMES '),
      item('g3', 'games'),
      item('a2', ' apps', 'Launcher'),
      item('s1', 'Simulatori'),
    ];
    const sections = catalogSections(catalog);
    expect(sections.map((s) => [s.key, s.kind, s.row, s.items.map((i) => i.id)])).toEqual([
      ['games', 'games', 'games', ['g1', 'g2', 'g3']],
      ['apps', 'tiles', 'apps', ['a1', 'a2']],
      ['row:Simulatori', 'tiles', 'Simulatori', ['s1']],
    ]);
  });

  it('una sola riga "Games" non crea una sezione di riquadri', () => {
    const sections = catalogSections([item('g1', 'Games')]);
    expect(sections).toHaveLength(1);
    expect(sections[0]?.kind).toBe('games');
  });
});
