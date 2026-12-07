export type JunctionMode = 'Automatic' | 'Manual' | 'Emergency' | 'Degraded'
export type SignalPhase = 'Green' | 'Yellow' | 'AllRed'
export type ControllerStatus = 'Unknown' | 'Pending' | 'Online' | 'Offline' | 'Degraded'
export type SignalColor = 'Red' | 'Yellow' | 'Green'
export type VehicleType = 'EMERGENCY' | 'TRUCK' | 'FORKLIFT' | 'EMPLOYEE_VEHICLE'

export interface MovementGroup {
  id: string
  name: string
  directions: string[]
}

export interface QueueStatus {
  direction: string
  vehicleType: string
  queueCount: number
  updatedAt: string
}

export interface JunctionDashboard {
  junctionId: string
  name: string
  directions: string[]
  movementGroups: MovementGroup[]
  mode: JunctionMode
  currentPhase: SignalPhase
  activeMovementGroupId: string | null
  pendingMovementGroupId: string | null
  desiredSignals: Record<string, SignalColor>
  actualSignals: Record<string, SignalColor> | null
  controllerStatus: ControllerStatus
  transitionDeadlineAt: string | null
  manualOverrideExpiresAt: string | null
  pendingControllerCommandId: string | null
  queues: QueueStatus[]
}

export interface CreateJunctionPayload {
  id: string
  name: string
  directions: string[]
  movementGroups: Array<{
    id: string
    name: string
    directions: string[]
    conflictsWithGroupIds: string[]
  }>
}

export interface TelemetryEventPayload {
  eventId: string
  junctionId: string
  vehicleId: string
  vehicleType: VehicleType
  direction: string
  eventType: 'VEHICLE_ARRIVED' | 'VEHICLE_CLEARED'
  sequenceNo: number
  occurredAt: string
}

async function request<T>(url: string, init?: RequestInit): Promise<T> {
  const headers = new Headers(init?.headers)
  if (init?.body && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json')
  }

  const response = await fetch(url, { ...init, headers })
  if (!response.ok) {
    const body = await response.text()
    let message = body || `${response.status} ${response.statusText}`
    if (body) {
      try {
        const problem = JSON.parse(body) as { detail?: unknown; title?: unknown }
        if (typeof problem.detail === 'string') {
          message = problem.detail
        } else if (typeof problem.title === 'string') {
          message = problem.title
        }
      } catch {
        message = body
      }
    }

    throw new Error(`${response.status}: ${message}`)
  }

  return (await response.json()) as T
}

export const api = {
  getJunctions: () => request<JunctionDashboard[]>('/api/junctions'),

  createJunction: (payload: CreateJunctionPayload) =>
    request<unknown>('/api/junctions', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  sendTelemetry: (payload: TelemetryEventPayload) =>
    request<unknown>('/api/telemetry/events', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  sendCommand: (junctionId: string, command: string, movementGroupId?: string) =>
    request<unknown>(`/api/junctions/${encodeURIComponent(junctionId)}/commands`, {
      method: 'POST',
      body: JSON.stringify({ command, movementGroupId }),
    }),

  sendControllerResponse: (junctionId: string, status: string) =>
    request<unknown>('/api/controller/ack', {
      method: 'POST',
      body: JSON.stringify({ junctionId, status }),
    }),
}
