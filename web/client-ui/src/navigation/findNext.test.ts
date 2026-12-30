import { describe, expect, it } from 'vitest';
import { findNext, type Candidate, type Rect } from './findNext';

const rect = (left: number, top: number, width: number, height: number): Rect => ({
  left,
  top,
  width,
  height,
});

// Griglia 4×2 di riquadri 200×100 con passo 220×120, poi una riga di 5 riquadri da 150 con passo 170.
function layout(): Candidate[] {
  const list: Candidate[] = [];
  for (let row = 0; row < 2; row++) {
    for (let col = 0; col < 4; col++) {
      list.push({
        id: `g${String(row + 1)}${String(col + 1)}`,
        rect: rect(col * 220, row * 120, 200, 100),
      });
    }
  }
  for (let col = 0; col < 5; col++) {
    list.push({ id: `n${String(col + 1)}`, rect: rect(col * 170, 260, 150, 100) });
  }
  return list;
}

function from(id: string): { current: Rect; others: Candidate[] } {
  const all = layout();
  const current = all.find((c) => c.id === id);
  if (current === undefined) throw new Error(id);
  return { current: current.rect, others: all.filter((c) => c !== current) };
}

describe('FE-05 navigazione spaziale (findNext)', () => {
  it('nella griglia 4×N sceglie il vicino diretto', () => {
    const { current, others } = from('g12');
    expect(findNext(current, others, 'right')).toBe('g13');
    expect(findNext(current, others, 'left')).toBe('g11');
    expect(findNext(current, others, 'down')).toBe('g22');
    expect(findNext(current, others, 'up')).toBeNull();
  });

  it('da riga 2 colonna 3 in giù va al riquadro stretto con il centro più vicino', () => {
    // Centro di g23: x = 550. Centri della riga stretta: 75, 245, 415, 585, 755 → n4.
    const { current, others } = from('g23');
    expect(findNext(current, others, 'down')).toBe('n4');
  });

  it('dalla colonna 4 a destra non c’è nessuno: niente giro dal bordo opposto', () => {
    expect(findNext(from('g14').current, from('g14').others, 'right')).toBeNull();
    expect(findNext(from('g24').current, from('g24').others, 'right')).toBeNull();
    expect(findNext(from('g11').current, from('g11').others, 'up')).toBeNull();
  });

  it('dalla riga stretta in su torna alla griglia', () => {
    const { current, others } = from('n1');
    expect(findNext(current, others, 'up')).toBe('g21');
  });

  it('a parità di punteggio vince l’ordine di registrazione', () => {
    const current = rect(100, 0, 100, 100);
    const candidates = [
      { id: 'a', rect: rect(0, 200, 100, 100) },
      { id: 'b', rect: rect(200, 200, 100, 100) },
    ];
    expect(findNext(current, candidates, 'down')).toBe('a');
    expect(findNext(current, [...candidates].reverse(), 'down')).toBe('b');
  });
});

// Geometria della Home a 1920 × 1080 (piano 068, par. 5.1): card 408 × 440 su 4 colonne (passo 440 × 472),
// riquadri 260 × 96 fino a 6 per riga (passo 284 × 120), sezione dei riquadri 124 px sotto l'ultima riga di card.
function homeLayout(games: number, apps: number): Candidate[] {
  const list: Candidate[] = [];
  for (let i = 0; i < games; i++) {
    list.push({
      id: String(i + 1).padStart(2, '0'),
      rect: rect(96 + (i % 4) * 440, 260 + Math.floor(i / 4) * 472, 408, 440),
    });
  }
  const appsTop = 260 + Math.ceil(games / 4) * 472 - 32 + 124;
  for (let i = 0; i < apps; i++) {
    list.push({
      id: `app${String(i + 1)}`,
      rect: rect(96 + (i % 6) * 284, appsTop + Math.floor(i / 6) * 120, 260, 96),
    });
  }
  return list;
}

/** Card a fuoco ingrandita (FE-12: `translateY(-12px) scale(1.04)`), come la misura `getBoundingClientRect`. */
const enlarged = (r: Rect): Rect => rect(r.left - 8.16, r.top - 20.8, 424.32, 457.6);

function on(
  list: Candidate[],
  id: string,
  zoom = false,
): (dir: 'up' | 'down' | 'left' | 'right') => string | null {
  const current = list.find((c) => c.id === id);
  if (current === undefined) throw new Error(id);
  const others = list.filter((c) => c !== current);
  const r = zoom ? enlarged(current.rect) : current.rect;
  return (dir) => findNext(r, others, dir);
}

describe('FE-05 righe e colonne sulla Home (piano 068)', () => {
  const home = homeLayout(6, 5);

  it('H1–H4 sinistra/destra restano nella riga: dal bordo il focus non si muove', () => {
    expect(on(home, '01')('left')).toBeNull();
    expect(on(home, '05')('left')).toBeNull();
    expect(on(home, '06')('right')).toBeNull();
    expect(on(home, 'app5')('right')).toBeNull();
  });

  it('H5–H8 su/giù vanno alla riga più vicina, poi alla colonna più vicina', () => {
    expect(on(home, '03')('down')).toBe('06');
    expect(on(home, '04')('down')).toBe('06');
    expect(on(home, 'app4')('up')).toBe('06');
    expect(on(home, 'app5')('up')).toBe('06');
  });

  it('H9–H11 vicini diretti nella griglia', () => {
    expect(on(home, '04')('right')).toBeNull();
    expect(on(home, '01')('right')).toBe('02');
    expect(on(home, '01')('down')).toBe('05');
    expect(on(home, '01')('up')).toBeNull();
    expect(on(home, '02')('left')).toBe('01');
    expect(on(home, '02')('down')).toBe('06');
  });

  it('H12–H13 dalla riga 2 su alla riga 1 e giù ai riquadri', () => {
    expect(on(home, '05')('up')).toBe('01');
    expect(on(home, '05')('down')).toBe('app1');
    expect(on(home, '06')('up')).toBe('02');
    expect(on(home, '06')('down')).toBe('app3');
  });

  it('H14–H16 dai riquadri', () => {
    const app1 = on(home, 'app1');
    expect(app1('up')).toBe('05');
    expect(app1('right')).toBe('app2');
    expect(app1('left')).toBeNull();
    expect(app1('down')).toBeNull();
    expect(on(home, 'app2')('up')).toBe('05');
    expect(on(home, 'app3')('up')).toBe('06');
  });
});

describe('FE-12 card a fuoco ingrandita (piano 068)', () => {
  const home = homeLayout(6, 5);

  it('F1 la 03 ingrandita resta nella riga 1', () => {
    const go = on(home, '03', true);
    expect(go('down')).toBe('06');
    expect(go('right')).toBe('04');
    expect(go('left')).toBe('02');
  });

  it('F2 la 06 ingrandita non entra nella riga 1 (711,2 > 700)', () => {
    const go = on(home, '06', true);
    expect(go('right')).toBeNull();
    expect(go('up')).toBe('02');
    expect(go('down')).toBe('app3');
  });

  it('F3 la 05 ingrandita: sinistra non si muove', () => {
    expect(on(home, '05', true)('left')).toBeNull();
  });
});

describe('FE-05 regola a righe e colonne (piano 068)', () => {
  it('G1 sinistra/destra solo tra elementi che si sovrappongono in verticale', () => {
    const candidates = [
      { id: 'A', rect: rect(200, 250, 100, 100) },
      { id: 'B', rect: rect(200, 310, 100, 100) },
    ];
    expect(findNext(rect(0, 0, 100, 300), candidates, 'right')).toBe('A');
  });

  it('G2 bordi che si toccano soltanto non sono sulla stessa riga', () => {
    const candidates = [{ id: 'C', rect: rect(200, 100, 100, 100) }];
    expect(findNext(rect(0, 0, 100, 100), candidates, 'right')).toBeNull();
  });

  it('G3 a parità di distanza orizzontale vince il centro verticale più vicino', () => {
    const candidates = [
      { id: 'D', rect: rect(200, 0, 100, 150) },
      { id: 'E', rect: rect(200, 220, 100, 100) },
    ];
    expect(findNext(rect(0, 100, 100, 200), candidates, 'right')).toBe('E');
  });

  it('G4 giù: la riga è data dal bordo più vicino e dalla sovrapposizione con quell’elemento', () => {
    const candidates = [
      { id: 'P', rect: rect(0, 400, 100, 100) },
      { id: 'Q', rect: rect(300, 420, 100, 50) },
      { id: 'R', rect: rect(0, 600, 100, 100) },
    ];
    expect(findNext(rect(0, 0, 100, 100), candidates, 'down')).toBe('P');
    expect(findNext(rect(300, 0, 100, 100), candidates, 'down')).toBe('Q');
  });

  it('G5 prima la riga, poi la colonna', () => {
    const candidates = [
      { id: 'S', rect: rect(300, 0, 100, 250) },
      { id: 'T', rect: rect(0, 300, 100, 100) },
    ];
    expect(findNext(rect(300, 500, 100, 100), candidates, 'up')).toBe('T');
  });

  it('G6 parità nella riga di arrivo: vince l’ordine di registrazione', () => {
    const current = rect(300, 0, 100, 100);
    const candidates = [
      { id: 'x', rect: rect(100, 300, 100, 100) },
      { id: 'y', rect: rect(500, 310, 100, 100) },
      { id: 'far', rect: rect(300, 600, 100, 100) },
    ];
    expect(findNext(current, candidates, 'down')).toBe('x');
    expect(findNext(current, [...candidates].reverse(), 'down')).toBe('y');
  });

  it('G7 righe di riquadri che vanno a capo si comportano come righe', () => {
    const home = homeLayout(6, 8);
    expect(on(home, 'app8')('up')).toBe('app2');
    expect(on(home, 'app6')('down')).toBe('app8');
    expect(on(home, 'app4')('down')).toBe('app8');
    expect(on(home, 'app8')('right')).toBeNull();
    expect(on(home, 'app7')('up')).toBe('app1');
  });
});
