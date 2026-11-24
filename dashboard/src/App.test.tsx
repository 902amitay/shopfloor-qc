import { describe, expect, it } from 'vitest'
import { renderToStaticMarkup } from 'react-dom/server'
import App from './App'

describe('App', () => {
  it('renders a row per characteristic with a status', () => {
    const html = renderToStaticMarkup(
      <App characteristics={[{ id: 'd:0', name: 'Centered', lsl: -3, usl: 3, samples: [-0.5, 0.5, -0.5, 0.5] }]} />,
    )
    expect(html).toContain('ShopFloor QC')
    expect(html).toContain('data-testid="row-d:0"')
    expect(html).toContain('status-capable')
  })

  it('renders the demo data by default', () => {
    const html = renderToStaticMarkup(<App />)
    expect(html).toContain('Shaft diameter (mm)')
    expect(html).toContain('Torque (Nm)')
  })

  it('renders a zero-variation characteristic without crashing', () => {
    const html = renderToStaticMarkup(
      <App characteristics={[{ id: 'stuck:0', name: 'Stuck sensor', lsl: 24, usl: 26, samples: [25, 25, 25, 25] }]} />,
    )
    expect(html).toContain('Stuck sensor')
    expect(html).toContain('n/a')
    expect(html).toContain('status-insufficient-data')
  })
})
