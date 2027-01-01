import { useState } from 'react'
import { Link } from 'react-router'
import { t } from '../i18n'
import { ATTENTION, useAttention } from '../lib/assistant'
import { PageState } from './PageState'
import { Pill } from './Pill'

/** Šta na terminalu sada traži čoveka, po hitnosti; klik vodi tamo gde se to rešava. */
export function AttentionList({ limit = 100 }: { limit?: number }) {
  const list = useAttention()
  const [all, setAll] = useState(false)
  if (!list.data) return <PageState queries={[list]} />
  if (list.data.length === 0) return <p className="muted">{t('Ništa ne traži pažnju.')}</p>
  const shown = all ? list.data : list.data.slice(0, limit)
  return (
    <>
      <ul className="attention">
        {shown.map((item, i) => (
          <li key={`${item.code}-${i}`}>
            <Pill tone={ATTENTION[item.level][1]}>{ATTENTION[item.level][0]}</Pill>
            <div>
              <Link to={item.route}>{item.text}</Link>
              <span className="sub">{item.advice}</span>
            </div>
          </li>
        ))}
      </ul>
      {shown.length < list.data.length && <button type="button" className="link" onClick={() => setAll(true)}>{t('Prikaži svih {n}', { n: list.data.length })}</button>}
    </>
  )
}
