import { useState } from 'react'
import { Group, Select, Stack, Text, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { t } from '../../i18n'
import { useRun } from '../../lib/useRun'
import type { LoadingOrder, OrderCheck, SiteRow } from './types'

type Line = { orderNumber: string; customerCode: string; productCode: string; quantity: string }
const empty: Line = { orderNumber: '', customerCode: '', productCode: '', quantity: '' }

/** Nalog za utovar koji centar šalje terminalu. Oznake su one koje terminal ima u svojim podacima; on ih i proverava. */
export function OrderForm({ sites, onDone }: { sites: SiteRow[]; onDone: () => void }) {
  const run = useRun()
  const [site, setSite] = useState<string | null>(sites.length === 1 ? sites[0].site.code : null)
  const [head, setHead] = useState({ shipmentNumber: '', carrierCode: '', vehicleRegistration: '', driverName: '', validTo: '' })
  const [lines, setLines] = useState<Line[]>([empty])
  const [check, setCheck] = useState<OrderCheck | null>(null)
  const goods = sites.find((s) => s.site.code === site)?.report?.goods ?? []
  const order = (): LoadingOrder => ({
    ...head,
    invalid: false,
    driverName: head.driverName.trim() || null,
    validTo: head.validTo ? new Date(`${head.validTo}T23:59:59`).toISOString() : null,
    items: lines.map((l, i) => ({ orderNumber: l.orderNumber.trim(), customerCode: l.customerCode.trim(), receiverCode: null, address: null, productCode: l.productCode.trim(), quantityL15: Number(l.quantity.replace(',', '.')) || 0, compartment: i + 1, exactQuantity: false })),
  })
  const edit = (i: number, change: Partial<Line>) => {
    setLines((all) => all.map((l, n) => (n === i ? { ...l, ...change } : l)))
    setCheck(null)
  }
  const field = (key: keyof typeof head, label: string, type = 'text') => <TextInput label={label} type={type} value={head[key]} onChange={(e) => setHead({ ...head, [key]: e.currentTarget.value })} />
  return (
    <div className="card pad">
      <Stack gap="sm">
        <h2>{t('Nov nalog iz centra')}</h2>
        <Group align="end" gap="sm">
          <Select label={t('Terminal')} data={sites.map((s) => ({ value: s.site.code, label: s.site.name }))} value={site} onChange={(v) => { setSite(v); setCheck(null) }} />
          {field('shipmentNumber', t('Broj naloga'))}
          {field('carrierCode', t('Oznaka prevoznika'))}
          {field('vehicleRegistration', t('Registracija vozila'))}
          {field('driverName', t('Vozač (ime i prezime)'))}
          {field('validTo', t('Važi do'), 'date')}
        </Group>
        {lines.map((l, i) => (
          <Group key={i} align="end" gap="sm" role="group" aria-label={t('Komora {number}', { number: i + 1 })}>
            <strong>{t('Komora {number}', { number: i + 1 })}</strong>
            <TextInput label={t('Porudžbina')} value={l.orderNumber} onChange={(e) => edit(i, { orderNumber: e.currentTarget.value })} />
            <TextInput label={t('Oznaka kupca')} value={l.customerCode} onChange={(e) => edit(i, { customerCode: e.currentTarget.value })} />
            {goods.length > 0 ? (
              <Select label={t('Proizvod')} data={[...new Map(goods.map((g) => [g.code, { value: g.code, label: g.name }])).values()]} value={l.productCode || null} onChange={(v) => edit(i, { productCode: v ?? '' })} />
            ) : (
              <TextInput label={t('Proizvod')} value={l.productCode} onChange={(e) => edit(i, { productCode: e.currentTarget.value })} />
            )}
            <TextInput label={t('Količina L15')} inputMode="decimal" value={l.quantity} onChange={(e) => edit(i, { quantity: e.currentTarget.value })} />
            {lines.length > 1 && <ActionButton small onClick={() => setLines(lines.filter((_, n) => n !== i))}>{t('Ukloni')}</ActionButton>}
          </Group>
        ))}
        {check && (
          <div role="status">
            {check.problems.length === 0 ? (
              <Text size="sm">{t('Terminal ima robu i mesto za ovaj nalog.')}</Text>
            ) : (
              <>
                <ul className="findings">{check.problems.map((p) => <li key={p}>{p}</li>)}</ul>
                <Text size="sm">{check.options.length ? t('Nalog može da primi: {names}.', { names: check.options.map((o) => o.name).join(', ') }) : t('Ni drugi terminali sada ne mogu da ga prime.')}</Text>
              </>
            )}
          </div>
        )}
        <Group gap="xs">
          <ActionButton primary onClick={async () => { if (site && (await run(() => api('POST', `/sites/${encodeURIComponent(site)}/orders`, order()), t('Nalog je poslat; terminal ga preuzima pri sledećem javljanju.')))) onDone() }}>{t('Pošalji terminalu')}</ActionButton>
          <ActionButton onClick={async () => { if (site) setCheck((await run(() => api<OrderCheck>('POST', `/sites/${encodeURIComponent(site)}/orders/check`, order()))) ?? null) }}>{t('Proveri robu i mesto')}</ActionButton>
          <ActionButton onClick={() => setLines([...lines, { ...empty, orderNumber: lines.at(-1)!.orderNumber, customerCode: lines.at(-1)!.customerCode }])}>{t('Dodaj komoru')}</ActionButton>
          <ActionButton onClick={onDone}>{t('Otkaži')}</ActionButton>
        </Group>
      </Stack>
    </div>
  )
}
