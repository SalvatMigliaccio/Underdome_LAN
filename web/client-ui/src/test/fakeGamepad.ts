// Controller finti per i test della Gamepad API (piano 059).

export interface FakePadOptions {
  id?: string;
  mapping?: GamepadMappingType;
  connected?: boolean;
  pressed?: readonly number[];
  axes?: readonly number[];
}

export function fakePad(options: FakePadOptions = {}): Gamepad {
  const pressed = new Set(options.pressed ?? []);
  const buttons = Array.from({ length: 17 }, (_, i) => ({
    pressed: pressed.has(i),
    touched: pressed.has(i),
    value: pressed.has(i) ? 1 : 0,
  }));
  return {
    id: options.id ?? 'Xbox 360 Controller (XInput STANDARD GAMEPAD)',
    index: 0,
    connected: options.connected ?? true,
    mapping: options.mapping ?? 'standard',
    timestamp: 0,
    axes: options.axes ?? [0, 0, 0, 0],
    buttons,
    hapticActuators: [],
    vibrationActuator: null,
  } as unknown as Gamepad;
}
