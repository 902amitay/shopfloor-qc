import { capabilityStatus, tryCapability } from './spc'
import { demoCharacteristics, type Characteristic } from './demoData'

interface AppProps {
  characteristics?: Characteristic[]
}

export default function App({ characteristics = demoCharacteristics }: AppProps) {
  return (
    <main>
      <h1>ShopFloor QC</h1>
      <p className="note">Skeleton dashboard showing demo data. Live gateway data arrives in a later milestone.</p>
      <table>
        <thead>
          <tr>
            <th>Characteristic</th>
            <th>LSL</th>
            <th>USL</th>
            <th>Cp</th>
            <th>Cpk</th>
            <th>Status</th>
          </tr>
        </thead>
        <tbody>
          {characteristics.map((c) => {
            const result = tryCapability(c.samples, c.lsl, c.usl)
            const status = result ? capabilityStatus(result.cpk) : 'insufficient-data'
            return (
              <tr key={c.id} data-testid={`row-${c.id}`}>
                <td>{c.name}</td>
                <td>{c.lsl}</td>
                <td>{c.usl}</td>
                <td>{result ? result.cp.toFixed(2) : 'n/a'}</td>
                <td>{result ? result.cpk.toFixed(2) : 'n/a'}</td>
                <td className={`status-${status}`}>{status.replace('-', ' ')}</td>
              </tr>
            )
          })}
        </tbody>
      </table>
    </main>
  )
}
