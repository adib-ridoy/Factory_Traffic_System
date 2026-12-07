import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react'
import {
  api,
  type CreateJunctionPayload,
  type JunctionDashboard,
  type SignalColor,
  type TelemetryEventPayload,
  type VehicleType,
} from './api'
import './App.css'

const REFRESH_INTERVAL_MS = 2000
const VEHICLE_TYPES: VehicleType[] = [
  'EMERGENCY',
  'TRUCK',
  'FORKLIFT',
  'EMPLOYEE_VEHICLE',
]
const DEFAULT_GROUPS = JSON.stringify(
  [
    {
      id: 'north-south',
      name: 'North / South',
      directions: ['north', 'south'],
      conflictsWithGroupIds: ['east-west'],
    },
    {
      id: 'east-west',
      name: 'East / West',
      directions: ['east', 'west'],
      conflictsWithGroupIds: ['north-south'],
    },
  ],
  null,
  2,
)

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function isStringArray(value: unknown): value is string[] {
  return Array.isArray(value) && value.every((item) => typeof item === 'string')
}

function parseMovementGroups(value: string): CreateJunctionPayload['movementGroups'] {
  const parsed: unknown = JSON.parse(value)
  if (!Array.isArray(parsed) || parsed.length === 0) {
    throw new Error('Movement groups must be a non-empty JSON array.')
  }

  return parsed.map((item, index) => {
    if (!isRecord(item)) {
      throw new Error(`Movement group ${index + 1} must be an object.`)
    }

    const { id, name, directions, conflictsWithGroupIds } = item
    if (
      typeof id !== 'string' ||
      typeof name !== 'string' ||
      !isStringArray(directions) ||
      directions.length === 0 ||
      (conflictsWithGroupIds !== undefined &&
        !isStringArray(conflictsWithGroupIds))
    ) {
      throw new Error(`Movement group ${index + 1} has invalid fields.`)
    }

    return {
      id,
      name,
      directions,
      conflictsWithGroupIds: conflictsWithGroupIds ?? [],
    }
  })
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : String(error)
}

function formatTime(value: string | null): string {
  if (!value) return '—'
  return new Date(value).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' })
}

function SignalPill({ color }: { color: SignalColor | null }) {
  return (
    <span className={`signal-pill ${color ? `signal-${color.toLowerCase()}` : 'signal-unknown'}`}>
      <span className="signal-dot" aria-hidden="true" />
      {color ?? 'Unknown'}
    </span>
  )
}

function App() {
  const [junctions, setJunctions] = useState<JunctionDashboard[]>([])
  const [selectedJunctionId, setSelectedJunctionId] = useState('')
  const [selectedDirection, setSelectedDirection] = useState('')
  const [selectedVehicleType, setSelectedVehicleType] = useState<VehicleType>('TRUCK')
  const [selectedMovementGroupId, setSelectedMovementGroupId] = useState('')
  const [controllerResponse, setControllerResponse] = useState('ACK')
  const [isLoading, setIsLoading] = useState(true)
  const [busyAction, setBusyAction] = useState('')
  const [connectionError, setConnectionError] = useState('')
  const [actionError, setActionError] = useState('')
  const [notice, setNotice] = useState('')
  const [stressSummary, setStressSummary] = useState('')
  const [lastUpdated, setLastUpdated] = useState<Date | null>(null)
  const [junctionIdInput, setJunctionIdInput] = useState('')
  const [junctionNameInput, setJunctionNameInput] = useState('')
  const [directionsInput, setDirectionsInput] = useState('north, south, east, west')
  const [movementGroupsInput, setMovementGroupsInput] = useState(DEFAULT_GROUPS)
  const requestVersion = useRef(0)

  const refreshDashboard = useCallback(async () => {
    const version = ++requestVersion.current
    try {
      const data = await api.getJunctions()
      if (version !== requestVersion.current) return

      setJunctions(data)
      setConnectionError('')
      setLastUpdated(new Date())
      setSelectedJunctionId((current) => {
        if (data.some((junction) => junction.junctionId === current)) return current
        return data[0]?.junctionId ?? ''
      })
    } catch (error) {
      if (version === requestVersion.current) {
        setConnectionError(errorMessage(error))
      }
    } finally {
      if (version === requestVersion.current) setIsLoading(false)
    }
  }, [])

  useEffect(() => {
    const initialLoadId = window.setTimeout(() => void refreshDashboard(), 0)
    const intervalId = window.setInterval(() => void refreshDashboard(), REFRESH_INTERVAL_MS)
    return () => {
      window.clearTimeout(initialLoadId)
      window.clearInterval(intervalId)
      requestVersion.current += 1
    }
  }, [refreshDashboard])

  const selectedJunction = junctions.find(
    (junction) => junction.junctionId === selectedJunctionId,
  )
  const activeDirection = selectedJunction?.directions.includes(selectedDirection)
    ? selectedDirection
    : selectedJunction?.directions[0] ?? ''
  const activeMovementGroupId = selectedJunction?.movementGroups.some(
    (group) => group.id === selectedMovementGroupId,
  )
    ? selectedMovementGroupId
    : selectedJunction?.movementGroups[0]?.id ?? ''

  const queueTotal = useMemo(
    () => selectedJunction?.queues.reduce((total, queue) => total + queue.queueCount, 0) ?? 0,
    [selectedJunction],
  )

  const transitionSeconds = selectedJunction?.transitionDeadlineAt
    && lastUpdated
    ? Math.max(
        0,
        Math.ceil(
          (new Date(selectedJunction.transitionDeadlineAt).getTime() - lastUpdated.getTime()) /
            1000,
        ),
      )
    : null

  async function runAction(label: string, action: () => Promise<unknown>) {
    setBusyAction(label)
    setActionError('')
    setNotice('')
    try {
      await action()
      setNotice(label)
    } catch (error) {
      setActionError(errorMessage(error))
    } finally {
      await refreshDashboard()
      setBusyAction('')
    }
  }

  function makeTelemetryPayload(
    eventType: TelemetryEventPayload['eventType'],
    vehicleType: VehicleType,
    direction: string,
    junctionId: string,
  ): TelemetryEventPayload {
    return {
      eventId: crypto.randomUUID(),
      junctionId,
      vehicleId: `operator-${crypto.randomUUID()}`,
      vehicleType,
      direction,
      eventType,
      sequenceNo: 1,
      occurredAt: new Date().toISOString(),
    }
  }

  function sendTelemetry(eventType: TelemetryEventPayload['eventType'], vehicleType = selectedVehicleType) {
    if (!selectedJunction || !activeDirection) return
    const label = eventType === 'VEHICLE_ARRIVED' ? 'Vehicle arrival recorded' : 'Vehicle clearance recorded'
    void runAction(label, () =>
      api.sendTelemetry(
        makeTelemetryPayload(eventType, vehicleType, activeDirection, selectedJunction.junctionId),
      ),
    )
  }

  function sendCommand(command: string, label: string, movementGroupId?: string) {
    if (!selectedJunction) return
    void runAction(label, () =>
      api.sendCommand(selectedJunction.junctionId, command, movementGroupId),
    )
  }

  function sendControllerResponse() {
    if (!selectedJunction) return
    void runAction(`Controller ${controllerResponse.toLowerCase()} submitted`, () =>
      api.sendControllerResponse(selectedJunction.junctionId, controllerResponse),
    )
  }

  function changeVehicleType(value: string) {
    const vehicleType = VEHICLE_TYPES.find((type) => type === value)
    if (vehicleType) setSelectedVehicleType(vehicleType)
  }

  function runConcurrentStressTest() {
    if (!selectedJunction) return
    const junctionId = selectedJunction.junctionId
    const directions = selectedJunction.directions
    const runId = crypto.randomUUID()
    const plannedEvents = Array.from({ length: 12 }, (_, index) => ({
      eventType: index % 3 === 1 ? 'VEHICLE_CLEARED' : 'VEHICLE_ARRIVED',
      vehicleType: VEHICLE_TYPES[index % VEHICLE_TYPES.length],
      direction: directions[index % directions.length],
    })) satisfies Array<{
      eventType: TelemetryEventPayload['eventType']
      vehicleType: VehicleType
      direction: string
    }>

    void runAction('Concurrent stress test completed', async () => {
      const results = await Promise.allSettled(
        plannedEvents.map((event, index) =>
          api.sendTelemetry({
            eventId: `${runId}-${index}`,
            junctionId,
            vehicleId: `stress-${runId}-${index}`,
            vehicleType: event.vehicleType,
            direction: event.direction,
            eventType: event.eventType,
            sequenceNo: 1,
            occurredAt: new Date().toISOString(),
          }),
        ),
      )
      const accepted = results.filter((result) => result.status === 'fulfilled').length
      const rejected = results.length - accepted
      setStressSummary(`${accepted} accepted · ${rejected} rejected · ${results.length} mixed events`)
      if (rejected > 0) {
        const firstFailure = results.find((result) => result.status === 'rejected')
        throw new Error(
          `${rejected} of ${results.length} requests failed. ${
            firstFailure?.status === 'rejected' ? errorMessage(firstFailure.reason) : ''
          }`,
        )
      }
    })
  }

  async function createJunction(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setActionError('')
    const directions = directionsInput
      .split(',')
      .map((direction) => direction.trim())
      .filter(Boolean)

    let movementGroups: CreateJunctionPayload['movementGroups']
    try {
      movementGroups = parseMovementGroups(movementGroupsInput)
    } catch (error) {
      setActionError(errorMessage(error))
      return
    }

    if (!junctionIdInput.trim() || !junctionNameInput.trim() || directions.length < 2) {
      setActionError('Enter an ID, a name, and at least two comma-separated directions.')
      return
    }

    const payload: CreateJunctionPayload = {
      id: junctionIdInput.trim(),
      name: junctionNameInput.trim(),
      directions,
      movementGroups,
    }
    await runAction('Junction created', async () => {
      await api.createJunction(payload)
      setSelectedJunctionId(payload.id)
      setJunctionIdInput('')
      setJunctionNameInput('')
    })
  }

  return (
    <div className="app-shell">
      <header className="topbar">
        <a className="brand" href="#overview" aria-label="Factory Traffic System home">
          <span className="brand-mark" aria-hidden="true">
            <svg viewBox="0 0 32 32" fill="none">
              <path d="M16 3 28 10v12l-12 7L4 22V10l12-7Z" />
              <path d="M16 9v14m-6-10 12 6m0-7-12 7" />
              <circle cx="16" cy="16" r="3" />
            </svg>
          </span>
          <span>
            <strong>FACTORY TRAFFIC</strong>
            <small>JUNCTION CONTROL</small>
          </span>
        </a>
        <div className="topbar-controls">
          <label className="junction-picker">
            <span>ACTIVE JUNCTION</span>
            <select
              aria-label="Select junction"
              value={selectedJunctionId}
              onChange={(event) => setSelectedJunctionId(event.target.value)}
              disabled={junctions.length === 0}
            >
              {junctions.length === 0 && <option value="">No junctions configured</option>}
              {junctions.map((junction) => (
                <option key={junction.junctionId} value={junction.junctionId}>
                  {junction.name} · {junction.junctionId}
                </option>
              ))}
            </select>
          </label>
          <span className={`connection-indicator ${connectionError ? 'is-offline' : ''}`}>
            <i aria-hidden="true" />
            {connectionError ? 'API disconnected' : 'Live connection'}
          </span>
        </div>
      </header>

      <main className="dashboard" id="overview">
        <section className="page-heading">
          <div>
            <p className="eyebrow">OPERATIONS CENTER <span> / </span> LIVE MONITOR</p>
            <h1>{selectedJunction?.name ?? 'Junction operations'}</h1>
            <p className="heading-subtitle">
              {selectedJunction
                ? `Monitoring ${selectedJunction.junctionId} · ${selectedJunction.directions.length} configured directions`
                : 'Create or select a junction to begin monitoring.'}
            </p>
          </div>
          <div className="sync-state">
            <span className={connectionError ? 'sync-dot is-error' : 'sync-dot'} />
            <span>{connectionError ? 'Refresh failed' : 'Auto-refresh · 2 sec'}</span>
            <small>{lastUpdated ? `Updated ${formatTime(lastUpdated.toISOString())}` : 'Waiting for API'}</small>
          </div>
        </section>

        {connectionError && (
          <div className="alert alert-error" role="alert">
            <strong>Live state could not be refreshed.</strong>
            <span>{connectionError}</span>
            <button type="button" className="text-button" onClick={() => void refreshDashboard()}>
              Retry
            </button>
          </div>
        )}
        {actionError && (
          <div className="alert alert-error" role="alert">
            <strong>Action failed.</strong>
            <span>{actionError}</span>
            <button type="button" className="alert-close" onClick={() => setActionError('')} aria-label="Dismiss error">
              ×
            </button>
          </div>
        )}
        {notice && (
          <div className="alert alert-success" role="status">
            <strong>{notice}</strong>
            <button type="button" className="alert-close" onClick={() => setNotice('')} aria-label="Dismiss message">
              ×
            </button>
          </div>
        )}

        {isLoading ? (
          <section className="empty-panel loading-panel" aria-live="polite">
            <span className="loader" />
            <h2>Connecting to junction network</h2>
            <p>Loading configuration, controller state, and vehicle queues…</p>
          </section>
        ) : !selectedJunction ? (
          <section className="empty-panel">
            <span className="empty-icon" aria-hidden="true">＋</span>
            <h2>No junction selected</h2>
            <p>Configure a junction below to start the live operator console.</p>
            <a className="button button-primary" href="#create-junction">Configure junction</a>
          </section>
        ) : (
          <>
            <section className="metric-grid" aria-label="Selected junction status">
              <article className="metric-card">
                <span className="metric-label">VEHICLES WAITING</span>
                <div className="metric-value">{queueTotal}<small>vehicles</small></div>
                <span className="metric-footnote">Across {selectedJunction.directions.length} directions</span>
                <span className="metric-icon icon-queue" aria-hidden="true">↗</span>
              </article>
              <article className="metric-card">
                <span className="metric-label">ACTIVE MODE</span>
                <div className="metric-value metric-word">{selectedJunction.mode}</div>
                <span className="metric-footnote">
                  {selectedJunction.currentPhase}
                  {selectedJunction.activeMovementGroupId
                    ? ` · ${selectedJunction.activeMovementGroupId}`
                    : ''}
                </span>
                <span className={`mode-chip mode-${selectedJunction.mode.toLowerCase()}`}>
                  <i aria-hidden="true" />
                  {selectedJunction.mode}
                </span>
              </article>
              <article className="metric-card">
                <span className="metric-label">CONTROLLER</span>
                <div className="metric-value metric-word">{selectedJunction.controllerStatus}</div>
                <span className="metric-footnote">
                  {selectedJunction.actualSignals ? 'Actual state reported' : 'Actual state unconfirmed'}
                </span>
                <span className={`controller-indicator status-${selectedJunction.controllerStatus.toLowerCase()}`} aria-hidden="true" />
              </article>
              <article className="metric-card">
                <span className="metric-label">TRANSITION</span>
                <div className="metric-value metric-word">
                  {transitionSeconds === null ? '—' : `${transitionSeconds}s`}
                </div>
                <span className="metric-footnote">
                  {transitionSeconds === null
                    ? selectedJunction.controllerStatus === 'Pending'
                      ? 'Waiting for controller confirmation'
                      : 'No transition scheduled'
                    : `Deadline ${formatTime(selectedJunction.transitionDeadlineAt)}`}
                </span>
                <span className="metric-icon icon-transition" aria-hidden="true">◷</span>
              </article>
            </section>

            <div className="content-grid">
              <div className="monitor-column">
                <section className="panel signal-panel">
                  <div className="panel-heading">
                    <div>
                      <p className="eyebrow">SIGNAL PLAN</p>
                      <h2>Desired vs actual</h2>
                    </div>
                    <span className={`status-badge status-${selectedJunction.controllerStatus.toLowerCase()}`}>
                      {selectedJunction.controllerStatus}
                    </span>
                  </div>
                  <div className="table-scroll">
                    <table className="signal-table">
                      <thead>
                        <tr>
                          <th>Direction</th>
                          <th>Desired</th>
                          <th>Actual</th>
                          <th>Queue</th>
                        </tr>
                      </thead>
                      <tbody>
                        {selectedJunction.directions.map((direction) => {
                          const queueCount = selectedJunction.queues
                            .filter((queue) => queue.direction.toLowerCase() === direction.toLowerCase())
                            .reduce((total, queue) => total + queue.queueCount, 0)
                          return (
                            <tr key={direction}>
                              <td><span className="direction-indicator" />{direction}</td>
                              <td><SignalPill color={selectedJunction.desiredSignals[direction] ?? null} /></td>
                              <td>
                                <SignalPill color={selectedJunction.actualSignals?.[direction] ?? null} />
                              </td>
                              <td className="queue-cell">{queueCount}</td>
                            </tr>
                          )
                        })}
                      </tbody>
                    </table>
                  </div>
                  <div className="signal-footnote">
                    <span><i className="legend-dot desired" /> Desired = requested plan</span>
                    <span><i className="legend-dot actual" /> Actual = controller-confirmed</span>
                  </div>
                </section>

                <section className="panel queue-panel">
                  <div className="panel-heading">
                    <div>
                      <p className="eyebrow">TRAFFIC TELEMETRY</p>
                      <h2>Vehicle queues</h2>
                    </div>
                    <span className="quiet-label">{selectedJunction.queues.length} active queue types</span>
                  </div>
                  {selectedJunction.queues.length === 0 ? (
                    <div className="table-empty">No vehicles are currently queued.</div>
                  ) : (
                    <div className="table-scroll">
                      <table>
                        <thead>
                          <tr><th>Direction</th><th>Vehicle type</th><th>Count</th><th>Last updated</th></tr>
                        </thead>
                        <tbody>
                          {selectedJunction.queues.map((queue) => (
                            <tr key={`${queue.direction}-${queue.vehicleType}`}>
                              <td className="direction-cell">{queue.direction}</td>
                              <td><span className={`vehicle-tag ${queue.vehicleType.toLowerCase()}`}>{queue.vehicleType}</span></td>
                              <td className="queue-cell">{queue.queueCount}</td>
                              <td className="time-cell">{formatTime(queue.updatedAt)}</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                  )}
                </section>
              </div>

              <aside className="control-column" aria-label="Junction controls">
                <section className="panel control-panel">
                  <div className="panel-heading">
                    <div>
                      <p className="eyebrow">OPERATOR ACTIONS</p>
                      <h2>Vehicle event</h2>
                    </div>
                    <span className="control-step">01</span>
                  </div>
                  <label className="field-label">
                    Direction
                    <select value={activeDirection} onChange={(event) => setSelectedDirection(event.target.value)}>
                      {selectedJunction.directions.map((direction) => (
                        <option key={direction} value={direction}>{direction}</option>
                      ))}
                    </select>
                  </label>
                  <label className="field-label">
                    Vehicle type
                    <select
                      value={selectedVehicleType}
                      onChange={(event) => changeVehicleType(event.target.value)}
                    >
                      {VEHICLE_TYPES.map((type) => <option key={type} value={type}>{type.replaceAll('_', ' ')}</option>)}
                    </select>
                  </label>
                  <div className="button-row">
                    <button
                      type="button"
                      className="button button-primary"
                      disabled={Boolean(busyAction)}
                      onClick={() => sendTelemetry('VEHICLE_ARRIVED')}
                    >
                      Record arrival
                    </button>
                    <button
                      type="button"
                      className="button button-secondary"
                      disabled={Boolean(busyAction)}
                      onClick={() => sendTelemetry('VEHICLE_CLEARED')}
                    >
                      Clear vehicle
                    </button>
                  </div>
                  <button
                    type="button"
                    className="button button-emergency button-full"
                    disabled={Boolean(busyAction)}
                    onClick={() => sendTelemetry('VEHICLE_ARRIVED', 'EMERGENCY')}
                  >
                    <span aria-hidden="true">!</span> Record emergency arrival
                  </button>
                  <p className="helper-text">Events are sequenced and added to the junction audit history.</p>
                </section>

                <section className="panel control-panel">
                  <div className="panel-heading">
                    <div>
                      <p className="eyebrow">SIGNAL CONTROL</p>
                      <h2>Manual override</h2>
                    </div>
                    <span className="control-step">02</span>
                  </div>
                  <label className="field-label">
                    Movement group
                    <select
                      value={activeMovementGroupId}
                      onChange={(event) => setSelectedMovementGroupId(event.target.value)}
                    >
                      {selectedJunction.movementGroups.map((group) => (
                        <option key={group.id} value={group.id}>{group.name}</option>
                      ))}
                    </select>
                  </label>
                  <button
                    type="button"
                    className="button button-primary button-full"
                    disabled={Boolean(busyAction) || selectedJunction.mode === 'Emergency' || selectedJunction.mode === 'Degraded'}
                    onClick={() => sendCommand('MANUAL_GREEN_REQUEST', 'Manual request submitted', activeMovementGroupId)}
                  >
                    Request manual green
                  </button>
                  <button
                    type="button"
                    className="button button-link button-full"
                    disabled={Boolean(busyAction)}
                    onClick={() => sendCommand('RETURN_TO_AUTOMATIC', 'Returned to automatic mode')}
                  >
                    Return to automatic
                  </button>
                  <p className="helper-text">Requests still follow the configured yellow and all-red clearance phases.</p>
                </section>

                <section className="panel control-panel">
                  <div className="panel-heading">
                    <div>
                      <p className="eyebrow">CONTROLLER SIMULATOR</p>
                      <h2>Send response</h2>
                    </div>
                    <span className="control-step">03</span>
                  </div>
                  <label className="field-label">
                    Response
                    <select value={controllerResponse} onChange={(event) => setControllerResponse(event.target.value)}>
                      <option value="ACK">ACK · confirm desired plan</option>
                      <option value="NACK">NACK · reject command</option>
                      <option value="OFFLINE">OFFLINE · controller unavailable</option>
                      <option value="DELAYED_ACK">DELAYED ACK · 3 seconds</option>
                    </select>
                  </label>
                  <button
                    type="button"
                    className="button button-dark button-full"
                    disabled={Boolean(busyAction) || !selectedJunction.pendingControllerCommandId}
                    onClick={sendControllerResponse}
                  >
                    {selectedJunction.pendingControllerCommandId ? 'Submit controller response' : 'No command awaiting response'}
                  </button>
                  {selectedJunction.pendingControllerCommandId && (
                    <p className="helper-text command-id">
                      Pending command <code>{selectedJunction.pendingControllerCommandId.slice(0, 8)}</code>
                    </p>
                  )}
                </section>
              </aside>
            </div>

            <section className="stress-panel">
              <div className="stress-copy">
                <span className="stress-icon" aria-hidden="true">
                  <svg viewBox="0 0 24 24" fill="none">
                    <path d="M4 17h4l3-10 3 10h6" />
                    <path d="M3 5h4M17 5h4M3 21h4m10 0h4" />
                  </svg>
                </span>
                <div>
                  <p className="eyebrow">SYSTEM RESILIENCE</p>
                  <h2>Concurrent Stress Test</h2>
                  <p>Fire 12 mixed, sequenced vehicle events in parallel and inspect the resulting live queues.</p>
                  {stressSummary && <strong className="stress-result">{stressSummary}</strong>}
                </div>
              </div>
              <button
                type="button"
                className="button button-stress"
                disabled={Boolean(busyAction)}
                onClick={runConcurrentStressTest}
              >
                {busyAction === 'Concurrent stress test completed' ? 'Running test…' : 'Run stress test'}
                <span aria-hidden="true">↗</span>
              </button>
            </section>
          </>
        )}

        <section className="panel create-panel" id="create-junction">
          <div className="panel-heading">
            <div>
              <p className="eyebrow">CONFIGURATION</p>
              <h2>Create a junction</h2>
            </div>
            <span className="quiet-label">Dynamic directions and movement groups</span>
          </div>
          <form onSubmit={(event) => void createJunction(event)}>
            <div className="create-fields">
              <label className="field-label">
                Junction ID
                <input
                  required
                  maxLength={100}
                  value={junctionIdInput}
                  placeholder="e.g. loading-bay-east"
                  onChange={(event) => setJunctionIdInput(event.target.value)}
                />
              </label>
              <label className="field-label">
                Display name
                <input
                  required
                  maxLength={200}
                  value={junctionNameInput}
                  placeholder="e.g. East Loading Bay"
                  onChange={(event) => setJunctionNameInput(event.target.value)}
                />
              </label>
              <label className="field-label field-directions">
                Directions <span className="field-hint">comma-separated</span>
                <input
                  required
                  value={directionsInput}
                  onChange={(event) => setDirectionsInput(event.target.value)}
                />
              </label>
            </div>
            <label className="field-label groups-editor">
              Movement groups <span className="field-hint">JSON configuration</span>
              <textarea
                rows={8}
                value={movementGroupsInput}
                onChange={(event) => setMovementGroupsInput(event.target.value)}
                spellCheck={false}
              />
            </label>
            <div className="create-footer">
              <p className="helper-text">Each group needs an ID, name, direction list, and optional conflicting group IDs.</p>
              <button type="submit" className="button button-primary" disabled={Boolean(busyAction)}>
                {busyAction === 'Junction created' ? 'Creating…' : 'Create junction'}
              </button>
            </div>
          </form>
        </section>

        <footer className="page-footer">
          <span>FACTORY TRAFFIC SYSTEM</span>
          <span>Live operator console <i /> {lastUpdated ? `Synced ${formatTime(lastUpdated.toISOString())}` : 'Awaiting connection'}</span>
        </footer>
      </main>
    </div>
  )
}

export default App
