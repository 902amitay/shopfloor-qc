// Static demo data for the skeleton UI. Replaced by the gateway API in the Dashboard milestone.
export interface Characteristic {
  id: string
  name: string
  lsl: number
  usl: number
  samples: number[]
}

export const demoCharacteristics: Characteristic[] = [
  { id: 'sim-01:0', name: 'Shaft diameter (mm)', lsl: 24.8, usl: 25.2, samples: [25.01, 24.98, 25.02, 25.0, 24.99, 25.03, 24.97, 25.01] },
  { id: 'sim-01:1', name: 'Bore depth (mm)', lsl: 11.9, usl: 12.1, samples: [12.02, 12.05, 11.98, 12.04, 12.06, 12.01, 12.03, 12.07] },
  { id: 'sim-01:2', name: 'Torque (Nm)', lsl: 39.0, usl: 41.0, samples: [40.6, 40.9, 40.2, 41.1, 40.8, 40.4, 40.7, 40.95] },
]
