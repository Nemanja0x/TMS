import type { SystemInfo } from '../api/types'

/** Da li su uređaji na terenu (kiosk, čitači kartica, LPR kamera) u simulaciji. */
export const fieldDevicesSimulated = (system: SystemInfo | null) => system?.ports.FieldDevices === 'Simulation'
