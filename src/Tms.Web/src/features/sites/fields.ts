import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { VERDICT } from '../blending/common'
import { KIND, PRIORITY } from '../tankWatch/labels'
import type { Approval } from './types'

/** Nazivi polja kao na ekranima na kojima se unose, da onaj ko odobrava ne čita oznake iz programa. */
const TANKS: Record<string, string> = {
  tankId: t('Rezervoar'), lowLowL: t('Nizak nizak, L'), lowL: t('Nizak, L'), highL: t('Visok, L'), highHighL: t('Visok visok, L'), criticalL: t('Kritična količina, L'), criticalLevelMm: t('Kritičan nivo, mm'),
  tempMinC: t('Najniža temperatura, °C'), tempMaxC: t('Najviša temperatura, °C'), maxRiseLph: t('Najbrže punjenje, L/h'), maxFallLph: t('Najbrže pražnjenje, L/h'), hysteresisL: t('Povratna razlika, L'), delaySeconds: t('Kašnjenje, s'),
  active: t('Prati ove granice'), note: t('Napomena'), sampleSeconds: t('Čitanje merača, s'), staleMinutes: t('Merenje zastareva posle, min'), flowMinutes: t('Protok iz poslednjih, min'), minFlowLph: t('Najmanji protok, L/h'),
  idleThresholdL: t('Prag za neočekivano kretanje, L'), idleHours: t('U kom vremenu, h'), settleMinutes: t('Smirivanje posle operacije, min'), frozenMinutes: t('Zamrznuto tokom operacije, min'), frozenIdleHours: t('Zamrznuto u miru, h'),
  maxShelveHours: t('Najduže utišavanje, h'), floodCount: t('Poplava: više od ovoliko alarma'), floodMinutes: t('Poplava: za koliko minuta'), remindMinutes: t('Ponovno obaveštenje posle, min'), testWarnDays: t('Najava roka probe, dana'),
  notifyFrom: t('Obaveštenja za prioritet i više'), blockCritical: t('Ne odobravaj nova točenja u rezervoar i iz rezervoara u kritičnom stanju'), priorities: t('Prioriteti alarma'), kind: t('Alarm'), priority: t('Prioritet'),
}
const BLENDING: Record<string, string> = {
  separateApprover: t('Odobrava neko drugi, a ne onaj ko je nalog napravio'), previousCargoCheck: t('Pre utovara proveri prethodni teret komore'), lineShareTolerance: t('Mešanje na liniji: dozvoljeno odstupanje udela, procentnih poena'),
  additiveTolerancePercent: t('Mešanje na liniji: dozvoljeno odstupanje aditiva, %'), materialId: t('Roba'), parts: t('Sastojci'), minPercent: t('Najmanje, %'), maxPercent: t('Najviše, %'), property: t('Svojstvo'), kind: t('Računa se'), source: t('Izvor'),
  points: t('Tabela indeksa'), value: t('Vrednost'), index: t('Indeks'), previousMaterialId: t('Prethodna roba'), nextMaterialId: t('Nova roba'), scope: t('Važi za'), verdict: t('Ocena'), steps: t('Koraci'), note: t('Napomena'),
  unNumber: t('UN broj'), hazardClass: t('Klasa opasnosti'), packingGroup: t('Pakovna grupa (I, II ili III)'), minTemperatureC: t('Najniža temperatura, °C'), maxTemperatureC: t('Najviša temperatura, °C'), minPressureBar: t('Najniži pritisak, bar'),
  maxPressureBar: t('Najviši pritisak, bar'), maxFillPercent: t('Najveće zauzeće, %'), pricePer1000: t('Cena za 1000 L'), downgradeToMaterialId: t('Spušta se u'), heatingRequired: t('Traži grejanje'), nitrogenRequired: t('Traži azot'),
}
const first = (x: Record<string, [string, unknown]>) => Object.fromEntries(Object.entries(x).map(([k, [label]]) => [k, label]))
const YES: Record<string, string> = { da: t('da'), ne: t('ne') }
/** Vrednosti sa spiska, po polju u kome stoje. */
const VALUES: Record<string, Record<string, Record<string, string>>> = {
  tanks: { kind: KIND, priority: first(PRIORITY), notifyFrom: first(PRIORITY), active: YES, blockCritical: YES },
  blending: {
    kind: { Volume: t('po zapremini'), Mass: t('po masi'), Index: t('po unetom indeksu'), Approximate: t('samo približno') }, scope: { Both: t('rezervoar i cisterna'), Tank: t('rezervoar'), Compartment: t('cisterna') },
    verdict: first(VERDICT), separateApprover: YES, previousCargoCheck: YES, heatingRequired: YES, nitrogenRequired: YES,
  },
}
const FIELDS: Record<string, Record<string, string>> = { tanks: TANKS, blending: BLENDING }

/** Izmena kako je čita čovek. Vrste bez spiska naziva ostaju kakve ih šalje servis. */
export function readable(kind: string, change: Approval['changes'][number]): Approval['changes'][number] {
  const names = FIELDS[kind]
  if (!names) return change
  const key = change.field.split('.').at(-1)!
  // parts[2].maxPercent: druga stavka spiska „Sastojci“
  const field = change.field.split('.').map((part) => { const m = /^(\w+)(?:\[(\d+)\])?$/.exec(part); return m ? `${names[m[1]] ?? m[1]}${m[2] ? ` ${m[2]}` : ''}` : part }).join(', ')
  const one = (name: string, value: string) => VALUES[kind][name]?.[value] ?? (/L(ph)?$/.test(name) && !Number.isNaN(Number(value)) ? fmt(Number(value)) : value)
  const show = (value: string | null) => value === null ? null
    : key === 'parts' || key === 'points' || key === 'priorities' ? value.replace(/(\w+)=([^,;]*)/g, (_, name: string, v: string) => `${names[name] ?? name}: ${one(name, v)}`) : one(key, value)
  return { field, old: show(change.old), new: show(change.new) }
}
