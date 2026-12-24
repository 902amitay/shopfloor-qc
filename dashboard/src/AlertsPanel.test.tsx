// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import AlertsPanel from './AlertsPanel'
import { ApiError, type Alert, type AlertsApi } from './alertsApi'
import { acknowledged, expectNoStorageUse, sampleAlert, stubWebStorage } from './testSupport'

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => false })
  Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' })
})

function fakeApi(list: Alert[] = [sampleAlert()], ack?: AlertsApi['acknowledge']) {
  const api = {
    list: vi.fn<AlertsApi['list']>().mockResolvedValue(list),
    acknowledge: vi.fn<AlertsApi['acknowledge']>(ack ?? (async (id, note) => acknowledged({ id, note, acknowledgedBy: 'https://issuer.example|me' }))),
  }
  return api
}

async function renderPanel(role: string | null, api = fakeApi(), onUnauthorized = vi.fn()) {
  const user = userEvent.setup()
  render(<AlertsPanel api={api} role={role} onUnauthorized={onUnauthorized} pollIntervalMs={0} />)
  await waitFor(() => expect(api.list).toHaveBeenCalled())
  await act(async () => {})
  return { user, api, onUnauthorized }
}

const ackButton = (id: number) => screen.queryByRole('button', { name: new RegExp(`^Acknowledge alert ${id},`) })

function setDocumentVisibility(hidden: boolean) {
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden })
  Object.defineProperty(document, 'visibilityState', {
    configurable: true,
    get: () => (hidden ? 'hidden' : 'visible'),
  })
  document.dispatchEvent(new Event('visibilitychange'))
}

describe('AlertsPanel list', () => {
  it('shows the alert fields and loads open alerts by default', async () => {
    const { api } = await renderPanel('Viewer')
    expect(api.list).toHaveBeenCalledWith({ state: 'Open', limit: 100 })
    const row = screen.getByTestId('alert-1')
    expect(within(row).getByText('High')).toBeTruthy()
    expect(within(row).getByText('Rule 1: one point beyond 3σ')).toBeTruthy()
    expect(within(row).getByText('press-01')).toBeTruthy()
    expect(within(row).getByText('Shaft diameter')).toBeTruthy()
    expect(within(row).getByText('25.31')).toBeTruthy()
    expect(within(row).getByText('2026-12-01 10:15:30 UTC')).toBeTruthy()
  })

  it('shows acknowledgement metadata for an acknowledged alert', async () => {
    await renderPanel('Viewer', fakeApi([acknowledged({ id: 2 })]))
    const row = screen.getByTestId('alert-2')
    expect(within(row).getByText('https://issuer.example|alice')).toBeTruthy()
    expect(within(row).getByText('Checked the gauge')).toBeTruthy()
    expect(within(row).getByText('2026-12-01 11:00:00 UTC')).toBeTruthy()
  })

  it('says so when no alert matches', async () => {
    await renderPanel('Viewer', fakeApi([]))
    expect(await screen.findByText('No alerts match these filters.')).toBeTruthy()
  })

  it('has an accessible table with column headers and labelled filters', async () => {
    await renderPanel('Viewer')
    expect(screen.getByRole('table')).toBeTruthy()
    expect(screen.getAllByRole('columnheader').length).toBe(8)
    for (const label of ['State', 'Device', 'From (UTC)', 'To (UTC, exclusive)', /^Limit/]) {
      expect(screen.getByLabelText(label)).toBeTruthy()
    }
    expect(screen.getByRole('status').getAttribute('aria-live')).toBe('polite')
  })

  it('warns when the limit was reached', async () => {
    const api = fakeApi([sampleAlert({ id: 1 }), sampleAlert({ id: 2 })])
    const user = userEvent.setup()
    render(<AlertsPanel api={api} role="Viewer" onUnauthorized={vi.fn()} pollIntervalMs={0} />)
    await screen.findByTestId('alert-1')
    await user.clear(screen.getByLabelText(/^Limit/))
    await user.type(screen.getByLabelText(/^Limit/), '2')
    await user.click(screen.getByRole('button', { name: 'Apply filters' }))
    expect(await screen.findByText(/The limit was reached/)).toBeTruthy()
    expect(api.list).toHaveBeenLastCalledWith({ state: 'Open', limit: 2 })
  })

  it('sends the chosen filters as an API query in UTC', async () => {
    const { user, api } = await renderPanel('Viewer')
    await user.selectOptions(screen.getByLabelText('State'), 'All')
    await user.type(screen.getByLabelText('Device'), 'press-01')
    await user.type(screen.getByLabelText('From (UTC)'), '2026-12-01T08:00')
    await user.type(screen.getByLabelText('To (UTC, exclusive)'), '2026-12-02T08:30')
    await user.click(screen.getByRole('button', { name: 'Apply filters' }))
    await waitFor(() =>
      expect(api.list).toHaveBeenLastCalledWith({
        device: 'press-01',
        from: '2026-12-01T08:00:00.000Z',
        to: '2026-12-02T08:30:00.000Z',
        limit: 100,
      }),
    )
  })

  it('validates filters before sending anything', async () => {
    const { user, api } = await renderPanel('Viewer')
    const calls = api.list.mock.calls.length
    await user.type(screen.getByLabelText('Device'), '../etc')
    await user.clear(screen.getByLabelText(/^Limit/))
    await user.type(screen.getByLabelText(/^Limit/), '5000')
    await user.type(screen.getByLabelText('From (UTC)'), '2026-12-02T08:00')
    await user.type(screen.getByLabelText('To (UTC, exclusive)'), '2026-12-01T08:00')
    await user.click(screen.getByRole('button', { name: 'Apply filters' }))
    expect(screen.getByLabelText('Device').getAttribute('aria-invalid')).toBe('true')
    expect(screen.getByText(/Enter a whole number from 1 to 1000/)).toBeTruthy()
    expect(screen.getByText('The end must be later than the start.')).toBeTruthy()
    expect(api.list.mock.calls.length).toBe(calls)
  })

  it('refreshes on demand and polls on an interval', async () => {
    vi.useFakeTimers()
    const api = fakeApi()
    render(<AlertsPanel api={api} role="Viewer" onUnauthorized={vi.fn()} pollIntervalMs={5000} />)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1)
    })
    expect(api.list).toHaveBeenCalledTimes(1)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5000)
    })
    expect(api.list).toHaveBeenCalledTimes(2)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5000)
    })
    expect(api.list).toHaveBeenCalledTimes(3)
    cleanup()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(20000)
    })
    expect(api.list).toHaveBeenCalledTimes(3)
  })

  it('pauses polling while the tab is hidden and resumes when it becomes visible', async () => {
    vi.useFakeTimers()
    const api = fakeApi()
    render(<AlertsPanel api={api} role="Viewer" onUnauthorized={vi.fn()} pollIntervalMs={5000} />)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1)
    })
    expect(api.list).toHaveBeenCalledTimes(1)

    await act(async () => {
      setDocumentVisibility(true)
    })
    // A visibilitychange to hidden must not poll, and interval ticks while hidden must be skipped.
    expect(api.list).toHaveBeenCalledTimes(1)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(15_000)
    })
    expect(api.list).toHaveBeenCalledTimes(1)

    await act(async () => {
      setDocumentVisibility(false)
    })
    // Becoming visible again polls immediately, then the interval continues.
    expect(api.list).toHaveBeenCalledTimes(2)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5000)
    })
    expect(api.list).toHaveBeenCalledTimes(3)
    cleanup()
    setDocumentVisibility(false)
  })
})

describe('role gating', () => {
  it.each(['Viewer', null, 'Nobody', 'qualityengineer'])('hides every acknowledge control for role %s', async (role) => {
    await renderPanel(role)
    expect(screen.queryByRole('button', { name: /Acknowledge/ })).toBeNull()
    expect(screen.queryByRole('columnheader', { name: 'Action' })).toBeNull()
  })

  it.each(['QualityEngineer', 'Admin'])('offers an enabled acknowledge button to %s, for open alerts only', async (role) => {
    await renderPanel(role, fakeApi([sampleAlert({ id: 1 }), acknowledged({ id: 2 })]))
    const open = ackButton(1) as HTMLButtonElement
    expect(open).toBeTruthy()
    expect(open.disabled).toBe(false)
    expect(ackButton(2)).toBeNull()
  })
})

describe('acknowledge', () => {
  it('opens a labelled form with focus in the note and sends the note once', async () => {
    const storages = stubWebStorage()
    const { user, api } = await renderPanel('QualityEngineer')
    await user.click(ackButton(1)!)
    const note = screen.getByLabelText('Note (optional)')
    expect(document.activeElement).toBe(note)
    expect(screen.getByRole('form', { name: 'Acknowledge alert 1' })).toBeTruthy()
    await user.type(note, '  Replaced the insert  ')
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))

    await waitFor(() => expect(api.acknowledge).toHaveBeenCalledTimes(1))
    expect(api.acknowledge).toHaveBeenCalledWith(1, 'Replaced the insert')
    expect(await screen.findByText(/Alert 1 is acknowledged by https:\/\/issuer\.example\|me at 2026-12-01 11:00:00 UTC\./)).toBeTruthy()
    expect(screen.queryByRole('form', { name: 'Acknowledge alert 1' })).toBeNull()
    // The row now shows the acknowledgement and offers no second acknowledge.
    expect(within(screen.getByTestId('alert-1')).getByText('Acknowledged')).toBeTruthy()
    expect(ackButton(1)).toBeNull()
    expectNoStorageUse(storages, expect)
  })

  it('sends no note when the field is blank, and the call never carries an acknowledger', async () => {
    const { user, api } = await renderPanel('Admin')
    await user.click(ackButton(1)!)
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    await waitFor(() => expect(api.acknowledge).toHaveBeenCalledWith(1, null))
    expect(api.acknowledge.mock.calls[0]).toHaveLength(2)
  })

  it('tells the user when the alert was already acknowledged and keeps the original details', async () => {
    const api = fakeApi([sampleAlert()], async (id) => acknowledged({ id, note: 'First note' }))
    const { user } = await renderPanel('QualityEngineer', api)
    await user.click(ackButton(1)!)
    await user.type(screen.getByLabelText('Note (optional)'), 'My note')
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    expect(await screen.findByText(/already acknowledged, so the original acknowledger, time and note were kept/)).toBeTruthy()
    expect(within(screen.getByTestId('alert-1')).getByText('First note')).toBeTruthy()
  })

  it('blocks an invalid note in the browser without calling the API', async () => {
    const { user, api } = await renderPanel('QualityEngineer')
    await user.click(ackButton(1)!)
    const note = screen.getByLabelText('Note (optional)')
    await user.click(note)
    await user.paste('x'.repeat(501))
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    expect((await screen.findByRole('alert')).textContent).toMatch(/at most 500 characters/)
    expect(note.getAttribute('aria-invalid')).toBe('true')
    expect(api.acknowledge).not.toHaveBeenCalled()

    await user.clear(note)
    await user.click(note)
    await user.paste('bad\u202etext')
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    expect((await screen.findByRole('alert')).textContent).toMatch(/control or bidirectional/)
    expect(api.acknowledge).not.toHaveBeenCalled()
  })

  it('shows a live character count measured like the API', async () => {
    const { user } = await renderPanel('QualityEngineer')
    await user.click(ackButton(1)!)
    await user.click(screen.getByLabelText('Note (optional)'))
    await user.paste('😀😀')
    expect(screen.getByText(/^4 \/ 500 characters/)).toBeTruthy()
  })

  it('closes on Escape and on Cancel and returns focus to the button', async () => {
    const { user } = await renderPanel('QualityEngineer')
    const button = ackButton(1)!
    await user.click(button)
    await user.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('form', { name: 'Acknowledge alert 1' })).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(button))
    await user.click(button)
    await user.click(screen.getByRole('button', { name: 'Cancel' }))
    await waitFor(() => expect(document.activeElement).toBe(button))
  })

  it('works from the keyboard alone', async () => {
    const { user, api } = await renderPanel('QualityEngineer')
    ackButton(1)!.focus()
    await user.keyboard('{Enter}')
    await user.keyboard('Looks fine')
    await user.tab()
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Acknowledge' }))
    await user.keyboard('{Enter}')
    await waitFor(() => expect(api.acknowledge).toHaveBeenCalledWith(1, 'Looks fine'))
  })

  it('disables the form while the request is pending and ignores a second submit', async () => {
    let finish: (a: Alert) => void = () => undefined
    const api = fakeApi([sampleAlert()], () => new Promise<Alert>((resolve) => (finish = resolve)))
    const { user } = await renderPanel('QualityEngineer', api)
    await user.click(ackButton(1)!)
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    const busy = (await screen.findByRole('button', { name: 'Acknowledging…' })) as HTMLButtonElement
    expect(busy.disabled).toBe(true)
    await user.keyboard('{Enter}')
    expect(api.acknowledge).toHaveBeenCalledTimes(1)
    await act(async () => finish(acknowledged()))
  })
})

describe('error handling', () => {
  async function failWith(error: ApiError, role = 'QualityEngineer') {
    const api = fakeApi([sampleAlert()], async () => {
      throw error
    })
    const ctx = await renderPanel(role, api)
    await ctx.user.click(ackButton(1)!)
    await ctx.user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    return ctx
  }

  it('sends a 401 back to sign-in', async () => {
    const { onUnauthorized } = await failWith(new ApiError('unauthorized', 401, 'x'))
    await waitFor(() => expect(onUnauthorized).toHaveBeenCalledTimes(1))
  })

  it('explains a 403 and keeps the form open for another try', async () => {
    await failWith(new ApiError('forbidden', 403, 'x'))
    expect((await screen.findByRole('alert')).textContent).toMatch(/refused this action.*CSRF/)
    expect(screen.getByRole('form', { name: 'Acknowledge alert 1' })).toBeTruthy()
  })

  it('shows a 400 note error on the note field', async () => {
    await failWith(new ApiError('validation', 400, 'x', { errors: { note: ['Must be at most 500 characters.'] } }))
    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toBe('Must be at most 500 characters.')
    expect(screen.getByLabelText('Note (optional)').getAttribute('aria-describedby')).toContain(alert.id)
  })

  it('shows other 400 problems as an alert', async () => {
    await failWith(new ApiError('validation', 400, 'x', { errors: { acknowledgedBy: ['The access token has no issuer and subject.'] } }))
    expect((await screen.findByRole('alert')).textContent).toBe('The access token has no issuer and subject.')
  })

  it('offers a retry after a 409', async () => {
    const { user, api } = await failWith(new ApiError('conflict', 409, 'x'))
    expect((await screen.findByRole('alert')).textContent).toMatch(/updated this alert at the same time/)
    api.acknowledge.mockResolvedValueOnce(acknowledged())
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    await waitFor(() => expect(api.acknowledge).toHaveBeenCalledTimes(2))
    expect(await screen.findByText(/Alert 1 is acknowledged/)).toBeTruthy()
  })

  it('reloads the list after a 404', async () => {
    const { api } = await failWith(new ApiError('notFound', 404, 'x'))
    expect((await screen.findByRole('alert')).textContent).toMatch(/no longer exists/)
    await waitFor(() => expect(api.list.mock.calls.length).toBeGreaterThanOrEqual(2))
  })

  it('shows Retry-After on a 429', async () => {
    await failWith(new ApiError('rateLimited', 429, 'x', { retryAfterSeconds: 12 }))
    expect((await screen.findByRole('alert')).textContent).toBe('Too many requests. Try again in 12 seconds.')
  })

  it('reports a network error', async () => {
    await failWith(new ApiError('network', 0, 'x'))
    expect((await screen.findByRole('alert')).textContent).toMatch(/could not be reached/)
  })

  it('shows list errors and keeps the previous rows', async () => {
    const api = fakeApi()
    const { user } = await renderPanel('Viewer', api)
    api.list.mockRejectedValueOnce(new ApiError('network', 0, 'x'))
    await user.click(screen.getByRole('button', { name: 'Refresh' }))
    expect((await screen.findByRole('alert')).textContent).toMatch(/could not be reached/)
    expect(screen.getByTestId('alert-1')).toBeTruthy()
  })

  it('treats a 502 (including an HTML nginx page) like a network error and keeps the last list', async () => {
    const api = fakeApi()
    const { user } = await renderPanel('Viewer', api)
    api.list.mockRejectedValueOnce(new ApiError('network', 502, 'The server could not be reached.'))
    await user.click(screen.getByRole('button', { name: 'Refresh' }))
    expect((await screen.findByRole('alert')).textContent).toBe('The server could not be reached. Check the connection and try again.')
    expect(screen.getByTestId('alert-1')).toBeTruthy()
  })

  it('shows a 403 on the list', async () => {
    const api = fakeApi()
    api.list.mockRejectedValue(new ApiError('forbidden', 403, 'x'))
    await renderPanel('Viewer', api)
    expect((await screen.findByRole('alert')).textContent).toMatch(/may not allow reading alerts/)
  })

  it('shows a 429 on the list with its Retry-After', async () => {
    const api = fakeApi()
    api.list.mockRejectedValue(new ApiError('rateLimited', 429, 'x', { retryAfterSeconds: 1 }))
    await renderPanel('Viewer', api)
    expect((await screen.findByRole('alert')).textContent).toBe('Too many requests. Try again in 1 second.')
  })

  it('sends a 401 on the list back to sign-in', async () => {
    const api = fakeApi()
    api.list.mockRejectedValue(new ApiError('unauthorized', 401, 'x'))
    const onUnauthorized = vi.fn()
    await renderPanel('Viewer', api, onUnauthorized)
    await waitFor(() => expect(onUnauthorized).toHaveBeenCalledTimes(1))
  })
})

describe('safe rendering', () => {
  const evil = '<img src=x onerror="window.__pwned=1"><script>window.__pwned=2</script><b>bold</b>'

  it('renders notes, devices and names as text, never as HTML', async () => {
    const alert = acknowledged({
      id: 3,
      device: evil,
      characteristic: '<i>char</i>',
      acknowledgedBy: '<a href="javascript:alert(1)">me</a>',
      note: evil,
      ruleName: '<u>rule</u>',
      severity: '"><svg onload=1>',
    })
    await renderPanel('QualityEngineer', fakeApi([alert]))
    const row = screen.getByTestId('alert-3')
    expect(row.querySelector('img, script, b, i, a, svg, u')).toBeNull()
    expect(row.textContent).toContain(evil)
    expect(row.textContent).toContain('<i>char</i>')
    expect(row.textContent).toContain('<a href="javascript:alert(1)">me</a>')
    expect((window as unknown as { __pwned?: number }).__pwned).toBeUndefined()
  })

  it('escapes the note in the acknowledge result message', async () => {
    const api = fakeApi([sampleAlert()], async (id) => acknowledged({ id, acknowledgedBy: '<b>x</b>' }))
    const { user } = await renderPanel('QualityEngineer', api)
    await user.click(ackButton(1)!)
    await user.click(screen.getByRole('button', { name: 'Acknowledge' }))
    const status = await screen.findByText(/is acknowledged by/)
    expect(status.querySelector('b')).toBeNull()
    expect(status.textContent).toContain('<b>x</b>')
  })

  it('never uses dangerouslySetInnerHTML-style insertion (no raw markup in any panel text)', async () => {
    const { user } = await renderPanel('QualityEngineer', fakeApi([sampleAlert({ device: evil })]))
    await user.click(ackButton(1)!)
    await user.type(screen.getByLabelText('Note (optional)'), 'plain')
    expect(document.body.querySelector('script, img')).toBeNull()
  })
})

describe('alerts table layout', () => {
  it('keeps rule names and the acknowledge button in non-wrapping cells inside a scrollable region', async () => {
    await renderPanel('QualityEngineer', fakeApi([sampleAlert({ rule: 4, ruleName: 'Rule4EightOnOneSide' })]))
    const region = screen.getByRole('region', { name: 'Alerts table' })
    const table = within(region).getByRole('table')
    expect(table.className).toBe('alerts')
    const row = within(table).getByTestId('alert-1')
    const ruleCell = within(row).getByText('Rule 4: eight in a row on one side')
    expect(ruleCell.getAttribute('title')).toBe('Rule4EightOnOneSide')
    expect(ruleCell.classList.contains('col-rule')).toBe(true)
    const button = ackButton(1)
    expect(button).not.toBeNull()
    expect(button?.closest('td')?.classList.contains('col-action')).toBe(true)
  })
})

describe('formatValue', () => {
  it('rounds floating-point noise to at most 4 decimals without trailing zeros', async () => {
    const { formatValue } = await import('./alertsView')
    expect(formatValue(25.060000000000002)).toBe('25.06')
    expect(formatValue(25.1)).toBe('25.1')
    expect(formatValue(25)).toBe('25')
    expect(formatValue(25.123456)).toBe('25.1235')
  })
})
