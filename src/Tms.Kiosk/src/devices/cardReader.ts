// Čitač kartica iza jednog sloja: tok prijave zna samo da je stigla kartica, ne i odakle.
//
// Danas postoje dva čitača: simulirani (kartica se bira na ekranu) i čitač koji se računaru kioska javlja kao tastatura.
// Čitač koji ide preko automatike (OPC UA) biće treći: servis će kiosku javljati očitanu karticu, a ovde se dodaje još jedna
// funkcija istog oblika. Ostatak kioska se ne menja.

export interface CardReader {
  /** Počinje da sluša kartice; vraća funkciju kojom se slušanje prekida. */
  listen(onCard: (tagSerial: string) => void): () => void
}

/** Čitač u simulaciji: karticu „prislanja" ekran, pozivom `present`. */
export interface SimulatedCardReader extends CardReader {
  present(tagSerial: string): void
}

export function simulatedReader(): SimulatedCardReader {
  const listeners = new Set<(tag: string) => void>()
  return {
    listen(onCard) {
      listeners.add(onCard)
      return () => void listeners.delete(onCard)
    },
    present(tagSerial) {
      for (const listener of listeners) listener(tagSerial)
    },
  }
}

export interface KeyboardReaderOptions {
  /** Najduži razmak između dva znaka iste kartice (ms). Čitač šalje znake za nekoliko milisekundi; čovek ne kuca tako brzo. */
  maxGapMs?: number
  /** Najmanji broj znakova kartice. */
  minLength?: number
  /** Odakle stižu tasteri i sat (zadaju se samo u testovima). */
  target?: Pick<Window, 'addEventListener' | 'removeEventListener'>
  now?: () => number
}

/**
 * Čitač koji se računaru javlja kao tastatura: otkuca serijski broj kartice i Enter (neki modeli Tab), vrlo brzo.
 *
 * Kartica je niz znakova u kom je svaki sledeći stigao brzo posle prethodnog, završen Enterom ili Tabom. Sve što liči na očitavanje
 * se zaustavlja pre nego što stigne do ekrana, pa Enter sa čitača ne može da „pritisne" dugme koje je u tom trenutku označeno.
 */
export function keyboardReader(options: KeyboardReaderOptions = {}): CardReader {
  const maxGap = options.maxGapMs ?? 60
  const minLength = options.minLength ?? 4
  const target = options.target ?? window
  const now = options.now ?? (() => performance.now())
  return {
    listen(onCard) {
      let buffer = ''
      let last = 0
      const onKey = (event: KeyboardEvent) => {
        if (event.ctrlKey || event.altKey || event.metaKey) return
        const at = now()
        const fast = buffer.length > 0 && at - last <= maxGap
        if (event.key === 'Enter' || event.key === 'Tab') {
          if (fast && buffer.length >= minLength) {
            event.preventDefault()
            event.stopPropagation()
            onCard(buffer)
          }
          buffer = ''
          return
        }
        if (event.key.length !== 1) return
        // Znak koji stigne posle pauze počinje novu karticu.
        buffer = fast ? buffer + event.key : event.key
        last = at
        // Drugi i svaki sledeći brz znak je sigurno sa čitača: ne ide dalje. Prvi se ne može razlikovati od tastera, pa prolazi.
        if (fast) {
          event.preventDefault()
          event.stopPropagation()
        }
      }
      target.addEventListener('keydown', onKey as EventListener, true)
      return () => target.removeEventListener('keydown', onKey as EventListener, true)
    },
  }
}

/** Bira čitač prema onome što servis javi u podacima kioska (`Kiosk:CardReader`). */
export const isSimulated = (reader: CardReader): reader is SimulatedCardReader => 'present' in reader
