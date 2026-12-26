import type { SystemInfo } from '../api/types'

/** Da li su uređaji na terenu (kiosk, čitači kartica, LPR kamera) u simulaciji. */
export const fieldDevicesSimulated = (system: SystemInfo | null) => system?.ports.FieldDevices === 'Simulation'

/** Priključci koji idu preko sistema automatike (OPC UA). */
const AUTOMATION_PORTS = ['PresetController', 'TankGauging', 'FieldDevices', 'RailScale']
/** Da li servis bar jednim priključkom radi sa pravom automatikom; tek tada ima smisla pitati za stanje veze. */
export const usesAutomation = (system: SystemInfo | null) => AUTOMATION_PORTS.some((port) => system?.ports[port] === 'Production')
