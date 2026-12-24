import { describe, expect, it } from 'vitest'
import { renderToStaticMarkup } from 'react-dom/server'
import App from './App'

describe('App', () => {
  it('renders the title and checks the session on load', () => {
    const html = renderToStaticMarkup(<App />)
    expect(html).toContain('ShopFloor QC')
    expect(html).toContain('Checking your session')
  })

  it('does not show capability data before sign-in', () => {
    const html = renderToStaticMarkup(<App />)
    expect(html).not.toContain('Capability')
    expect(html).not.toContain('demo data')
    expect(html).not.toContain('Shaft diameter (mm)')
  })
})
