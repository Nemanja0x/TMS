import { Loader } from '@mantine/core'

type QueryState = { data: unknown; error: Error | null }

/**
 * Prikaz dok ekran još nema podatke: učitavanje, ili greška prvog čitanja.
 * Ekran ga koristi samo dok podataka nema. Kada jednom stignu, neuspelo osvežavanje ne sklanja ono što je na ekranu,
 * pa kratak prekid veze ne prazni stranu koja se sama osvežava.
 */
export function PageState({ queries }: { queries: QueryState[] }) {
  const failed = queries.find((q) => q.data === undefined && q.error)
  return <div className="card">{failed ? <>Greška pri učitavanju: {failed.error!.message}</> : <Loader size="sm" />}</div>
}
