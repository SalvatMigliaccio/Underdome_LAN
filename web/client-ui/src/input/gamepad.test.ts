import { describe, expect, it } from 'vitest';
import { fakePad } from '../test/fakeGamepad';
import { createGamepadReader, selectGamepads } from './gamepad';

const A = 0;
const B = 1;
const LB = 4;
const RB = 5;
const START = 9;
const DPAD_DOWN = 13;

describe('FE-05 lettore del controller: fronte di pressione e ripetizione', () => {
  it('A tenuto premuto per 10 letture genera un solo confirm', () => {
    const reader = createGamepadReader();
    reader.read([], 0); // prima lettura dopo la creazione (vale come ripresa)
    const actions = [];
    for (let i = 1; i <= 10; i++) {
      actions.push(...reader.read([fakePad({ pressed: [A] })], i * 16));
    }
    expect(actions).toEqual(['confirm']);
  });

  it('croce giù tenuta 1 s: down a 0, 400, 520, 640, 760, 880, 1000 ms', () => {
    const reader = createGamepadReader();
    reader.read([], -10);
    const times: number[] = [];
    for (let t = 0; t <= 1000; t += 10) {
      for (const action of reader.read([fakePad({ pressed: [DPAD_DOWN] })], t)) {
        expect(action).toBe('down');
        times.push(t);
      }
    }
    expect(times).toEqual([0, 400, 520, 640, 760, 880, 1000]);
  });

  it('dopo il rilascio una nuova pressione genera di nuovo l’azione', () => {
    const reader = createGamepadReader();
    reader.read([], 0);
    expect(reader.read([fakePad({ pressed: [A] })], 10)).toEqual(['confirm']);
    expect(reader.read([fakePad()], 20)).toEqual([]);
    expect(reader.read([fakePad({ pressed: [A] })], 30)).toEqual(['confirm']);
  });

  it('LB, RB, B e Start: prevSection, nextSection, back, menu', () => {
    const reader = createGamepadReader();
    reader.read([], 0);
    expect(reader.read([fakePad({ pressed: [LB, RB, B, START] })], 10)).toEqual([
      'back',
      'prevSection',
      'nextSection',
      'menu',
    ]);
  });

  it('stick asse 1 = 0,3 non fa nulla, 0,8 genera down', () => {
    const reader = createGamepadReader();
    reader.read([], 0);
    expect(reader.read([fakePad({ axes: [0, 0.3, 0, 0] })], 10)).toEqual([]);
    expect(reader.read([fakePad({ axes: [0, 0.8, 0, 0] })], 20)).toEqual(['down']);
    expect(reader.read([fakePad({ axes: [-0.9, 0, 0, 0] })], 30)).toEqual(['left']);
    expect(reader.read([fakePad({ axes: [0, -0.9, 0, 0] })], 40)).toEqual(['up']);
    expect(reader.read([fakePad({ axes: [0.9, 0, 0, 0] })], 50)).toEqual(['right']);
  });

  it('più controller sommati: un tasto tenuto su due controller vale una volta', () => {
    const reader = createGamepadReader();
    reader.read([], 0);
    expect(reader.read([fakePad({ pressed: [A] }), fakePad({ pressed: [A] })], 10)).toEqual([
      'confirm',
    ]);
    expect(reader.read([fakePad(), fakePad({ pressed: [A] })], 20)).toEqual([]);
  });

  it('FE-04 dopo reset() un pulsante già premuto non genera azioni finché non viene rilasciato', () => {
    const reader = createGamepadReader();
    reader.read([], 0);
    expect(reader.read([fakePad({ pressed: [A, DPAD_DOWN] })], 10)).toEqual(['down', 'confirm']);
    reader.reset();
    for (let t = 20; t <= 2000; t += 20) {
      expect(reader.read([fakePad({ pressed: [A, DPAD_DOWN] })], t)).toEqual([]);
    }
    expect(reader.read([fakePad()], 2020)).toEqual([]);
    expect(reader.read([fakePad({ pressed: [A] })], 2040)).toEqual(['confirm']);
  });
});

describe('FE-07 controller ammessi', () => {
  it('DualSense con mappatura standard: Croce conferma, Cerchio torna indietro', () => {
    const dualSense = (pressed: number[]) =>
      fakePad({
        id: 'DualSense Wireless Controller (STANDARD GAMEPAD Vendor: 054c Product: 0ce6)',
        pressed,
      });
    const reader = createGamepadReader();
    reader.read([], 0);
    const pads = selectGamepads([dualSense([A])], []);
    expect(pads).toHaveLength(1);
    expect(reader.read(pads, 10)).toEqual(['confirm']);
    expect(reader.read(selectGamepads([dualSense([B])], []), 20)).toEqual(['back']);
  });

  it('volante Fanatec escluso dal profilo e pad senza mappatura standard non producono azioni', () => {
    const wheel = fakePad({ id: 'Fanatec ClubSport (Vendor: 0eb7)', pressed: [A, DPAD_DOWN] });
    const generic = fakePad({ id: 'Generic USB Joystick', mapping: '', pressed: [A] });
    const pads = selectGamepads([wheel, generic, null], ['fanatec']);
    expect(pads).toEqual([]);
    const reader = createGamepadReader();
    reader.read([], 0);
    expect(reader.read(pads, 10)).toEqual([]);
  });

  it('il confronto con gli esclusi non distingue maiuscole e ignora le voci vuote', () => {
    const wheel = fakePad({ id: 'FANATEC Podium (Vendor: 0eb7)' });
    const xbox = fakePad();
    expect(selectGamepads([wheel, xbox], ['  Fanatec ', '', '   '])).toEqual([xbox]);
  });

  it('controller scollegati sono ignorati', () => {
    expect(selectGamepads([fakePad({ connected: false })], [])).toEqual([]);
  });
});
