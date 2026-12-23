import { useEffect, useRef } from 'react'
import { TextInput } from '@mantine/core'

type Props = {
  value: number
  label: string
  min?: number
  width?: number
  /** Poziva se kada korisnik završi unos: izlaskom iz polja, tasterom Enter ili strelicama polja. */
  onCommit: (value: number) => void
}

/**
 * Broj koji se čuva čim se unos završi, bez dugmeta „Sačuvaj" (npr. najveći broj vozila na ostrvu).
 * Vrednost sa servisa se upisuje u polje samo dok korisnik ne kuca u njemu, da osvežavanje strane ne prekine unos.
 */
export function CommitNumberInput({ value, label, min, width = 80, onCommit }: Props) {
  const input = useRef<HTMLInputElement>(null)
  const commit = useRef(onCommit)
  useEffect(() => {
    commit.current = onCommit
  })
  useEffect(() => {
    const element = input.current!
    // Događaj pregledača „change" stiže na kraju unosa; React-ov onChange stiže posle svakog znaka.
    const changed = () => {
      if (element.value !== '') commit.current(Number(element.value))
    }
    element.addEventListener('change', changed)
    return () => element.removeEventListener('change', changed)
  }, [])
  useEffect(() => {
    const element = input.current!
    if (document.activeElement !== element) element.value = String(value)
  }, [value])
  return <TextInput ref={input} type="number" min={min} w={width} aria-label={label} defaultValue={value} />
}
