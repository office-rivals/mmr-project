import { renderToStaticMarkup } from 'react-dom/server';
import { expect, it } from 'vitest';
import {
  DeviceStatus,
  deviceProblems,
  unassignedDevices,
} from './device-health';
import type { BeamStatus, DeviceResponse } from './api';

const now = Date.parse('2026-10-16T12:00:00Z');
const device = (extra: Partial<DeviceResponse> = {}): DeviceResponse => ({
  id: '1',
  deviceId: 'fb-0123456789ab',
  claimed: true,
  role: 'Goal',
  tableId: 't1',
  lastSeenAt: '2026-10-16T11:00:00Z',
  lowBatt: false,
  ...extra,
});
const beam = (health: string) =>
  ({ health, mode: 'a', amb_ua: 0, lit1_ua: 70, margin: 6, checked_s: 0 }) as
    BeamStatus | never;
const kinds = (d: DeviceResponse) =>
  deviceProblems(d, now).map((p) => [p.text, p.severe]);

it('is quiet for a healthy, recently seen device', () => {
  expect(kinds(device({ lastStatus: { beam: beam('ok') } }))).toEqual([]);
  expect(kinds(device({ claimed: false, lowBatt: true }))).toEqual([]);
});

it('lists every problem, worst first', () => {
  expect(
    kinds(
      device({
        lowBatt: true,
        lastSeenAt: '2026-10-14T12:00:00Z',
        lastStatus: { reason: 'wrong_board' },
      })
    )
  ).toEqual([
    ['Wrong firmware', true],
    ['Silent for over 36 h', true],
    ['Battery low', false],
  ]);
  expect(kinds(device({ lastStatus: { reason: 'cutoff' } }))).toEqual([
    ['Battery empty', true],
  ]);
  expect(kinds(device({ lastSeenAt: null }))).toEqual([
    ['Silent for over 36 h', true],
  ]);
});

it('flags any beam state but OK, unknown ones as a warning', () => {
  expect(kinds(device({ lastStatus: { beam: beam('blocked') } }))).toEqual([
    ['Beam blocked', true],
  ]);
  expect(kinds(device({ lastStatus: { beam: beam('ambient_high') } }))).toEqual(
    [['Too much light', false]]
  );
  expect(kinds(device({ lastStatus: { beam: beam('new_state') } }))).toEqual([
    ['Beam: new_state', false],
  ]);
});

it('shows one status per device: the worst problem, else OK', () => {
  const status = (d: DeviceResponse) =>
    renderToStaticMarkup(<DeviceStatus problems={deviceProblems(d, now)} />);
  expect(status(device())).toContain('OK');
  // A severe beam outranks the low battery listed before it.
  const both = status(
    device({ lowBatt: true, lastStatus: { beam: beam('blocked') } })
  );
  expect(both).toContain('Beam blocked');
  expect(both).toContain('+1');
  expect(both).not.toContain('Battery low<');
});

it('lists the devices no table card shows, freshly woken first', () => {
  const devices = [
    device({ deviceId: 'at-table' }),
    device({ deviceId: 'new', claimed: false, tableId: null }),
    // Its table was deleted: the API keeps it claimed, with no table.
    device({
      deviceId: 'table-gone',
      tableId: null,
      lastSeenAt: '2026-10-16T11:30:00Z',
    }),
  ];
  expect(
    unassignedDevices(devices, [{ id: 't1' }]).map((d) => d.deviceId)
  ).toEqual(['table-gone', 'new']);
});
