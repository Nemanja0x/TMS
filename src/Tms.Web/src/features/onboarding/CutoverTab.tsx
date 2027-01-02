import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { dt } from '../../lib/format'
import { ask, Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import type { CutoverItem, CutoverView } from './types'

/** Šta mora da bude ispunjeno pre nego što se stari sistem ugasi, i ko je to potvrdio. */
export function CutoverTab() {
  const run = useRun()
  const q = useQuery({ queryKey: ['setup', 'cutover'], queryFn: () => api<CutoverView>('GET', '/setup/cutover') })
  if (!q.data) return <PageState queries={[q]} />
  const { items, ready } = q.data
  const confirm = (i: CutoverItem) =>
    run(async () => {
      const note = await ask(t('Kako je provereno? (može da ostane prazno)'), '')
      if (note === null) throw new Cancelled()
      return api('POST', '/setup/cutover', { key: i.key, confirmed: true, note, version: i.version })
    }, t('Uslov je potvrđen.'))
  const withdraw = (i: CutoverItem) => run(() => api('POST', '/setup/cutover', { key: i.key, confirmed: false, note: i.note, version: i.version }), t('Potvrda je povučena.'))
  const add = () =>
    run(async () => {
      const title = await ask(t('Koji još uslov mora da bude ispunjen?'), '')
      if (title === null) throw new Cancelled()
      return api('POST', '/setup/cutover/conditions', { title })
    }, t('Sačuvano.'))
  const remove = (i: CutoverItem) =>
    run(async () => {
      if (!(await confirmAction(t('Obrisati uslov „{title}“?', { title: i.title })))) throw new Cancelled()
      return api('DELETE', `/setup/cutover/${i.id}?version=${i.version}`)
    }, t('Obrisano.'))
  return (
    <div className="card">
      <div className="row spread">
        <div className="row">
          <h2>{ready ? t('Svi uslovi su potvrđeni') : t('Potvrđeno {n} od {total} uslova', { n: items.filter((i) => i.confirmed && i.holds !== false).length, total: items.length })}</h2>
        </div>
        <ActionButton onClick={add}>{t('Dodaj uslov')}</ActionButton>
      </div>
      <p className="muted">{t('Odluku o prelasku donosite vi. TMS proverava samo ono što vidi u podacima.')}</p>
      <ul className="findings">
        {items.map((i) => (
          <li key={i.key} className="row spread" aria-label={i.title}>
            <div>
              <strong>{i.title}</strong> {i.confirmed && i.holds !== false ? <Pill tone="ok">{t('potvrđeno')}</Pill> : i.confirmed ? <Pill tone="bad">{t('potvrđeno, a više ne važi')}</Pill> : i.holds === false ? <Pill tone="warn">{t('nije ispunjeno')}</Pill> : <Pill>{t('čeka potvrdu')}</Pill>}
              <span className="sub">{i.evidence ?? i.why}</span>
              {i.confirmed && <span className="sub">{t('{by}, {time}', { by: i.by ?? '', time: dt(i.atUtc) })} {i.note}</span>}
            </div>
            <div className="row">
              {i.confirmed ? <ActionButton small onClick={() => withdraw(i)}>{t('Povuci potvrdu')}</ActionButton> : i.holds !== false && <ActionButton small primary onClick={() => confirm(i)} label={t('Potvrdi: {title}', { title: i.title })}>{t('Potvrdi')}</ActionButton>}
              {i.own && <ActionButton small danger onClick={() => remove(i)}>{t('Obriši')}</ActionButton>}
            </div>
          </li>
        ))}
      </ul>
    </div>
  )
}
