// Mali zajednički delovi za stranu vozača i ekrane operatera.
import { useRef, useState, type PointerEvent, type ReactNode } from 'react'
import { Button } from '@mantine/core'
import { language, languages, setLanguage, t } from '../../i18n'

/** QR kod koji je servis već izračunao, kao SVG putanja. */
export const Qr = ({ size, path }: { size: number; path: string }) => (
  <svg role="img" aria-label={t('QR kod')} viewBox={`0 0 ${size} ${size}`} width={240} height={240} style={{ background: '#fff', maxWidth: '100%' }} shapeRendering="crispEdges"><path d={path} fill="#000" /></svg>
)
/** Crtež potpisa. */
export const Drawing = ({ path, width = 180 }: { path: string; width?: number }) => (
  <svg role="img" aria-label={t('Potpis')} viewBox="0 0 600 200" width={width} style={{ background: '#fff', border: '1px solid var(--line)', borderRadius: 8 }}><path d={path} fill="none" stroke="#111" strokeWidth={4} strokeLinecap="round" strokeLinejoin="round" /></svg>
)

/** Okvir strana bez prijave: uska kolona, izbor jezika i ništa iz aplikacije. */
export function PublicFrame({ title, children }: { title: string; children: ReactNode }) {
  return (
    <main style={{ maxWidth: 560, margin: '0 auto', padding: 12 }}>
      <div className="row" style={{ justifyContent: 'space-between', marginBottom: 10 }}>
        <h1 style={{ fontSize: 20, margin: 0 }}>{title}</h1>
        <div className="row">
          {languages.map((l) => <Button key={l.value} size="compact-sm" variant={l.value === language() ? 'filled' : 'default'} aria-pressed={l.value === language()} onClick={() => setLanguage(l.value)}>{l.label}</Button>)}
        </div>
      </div>
      {children}
    </main>
  )
}

const WIDTH = 600
const HEIGHT = 200
const line = (strokes: number[][]) => strokes.map((s) => s.map((v, i) => (i % 2 ? `${v}` : `${i ? 'L' : 'M'}${v} `)).join('')).join('')

/** Polje za potpis prstom. Vraća poteze kao brojeve; sliku od njih pravi servis. */
export function SignaturePad({ onSign }: { onSign: (strokes: number[][]) => Promise<void> }) {
  const [strokes, setStrokes] = useState<number[][]>([])
  const [busy, setBusy] = useState(false)
  const drawing = useRef(false)
  const point = (e: PointerEvent<SVGSVGElement>) => {
    const box = e.currentTarget.getBoundingClientRect()
    const scale = (value: number, size: number, max: number) => Math.min(max, Math.max(0, Math.round((value / (size || max)) * max)))
    return [scale(e.clientX - box.left, box.width, WIDTH), scale(e.clientY - box.top, box.height, HEIGHT)]
  }
  return (
    <div>
      <svg
        role="img"
        aria-label={t('Polje za potpis')}
        viewBox={`0 0 ${WIDTH} ${HEIGHT}`}
        style={{ width: '100%', background: '#fff', border: '1px solid var(--line)', borderRadius: 8, touchAction: 'none', display: 'block' }}
        onPointerDown={(e) => {
          drawing.current = true
          const first = point(e)
          setStrokes((all) => [...all, first])
        }}
        onPointerMove={(e) => {
          if (!drawing.current) return
          const next = point(e)
          setStrokes((all) => [...all.slice(0, -1), [...(all.at(-1) ?? []), ...next]])
        }}
        onPointerUp={() => (drawing.current = false)}
        onPointerLeave={() => (drawing.current = false)}
      >
        <path d={line(strokes)} fill="none" stroke="#111" strokeWidth={4} strokeLinecap="round" strokeLinejoin="round" />
      </svg>
      <p className="muted">{t('Potpišite se prstom. Ovo nije kvalifikovani elektronski potpis.')}</p>
      <div className="row">
        <Button variant="filled" loading={busy} disabled={!strokes.length} onClick={() => { setBusy(true); void onSign(strokes).finally(() => setBusy(false)) }}>{t('Potpiši')}</Button>
        <Button onClick={() => setStrokes([])}>{t('Obriši potez')}</Button>
      </div>
    </div>
  )
}
