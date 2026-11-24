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
})
