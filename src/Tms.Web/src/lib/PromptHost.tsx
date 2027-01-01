import { useState, useSyncExternalStore } from 'react'
import { Button, Group, Modal, Stack, Text, TextInput } from '@mantine/core'
import { settle, snapshot, subscribe, type Pending } from './prompts'
import { t } from '../i18n'

function AskDialog({ item }: { item: Extract<Pending, { kind: 'ask' }> }) {
  const [value, setValue] = useState(item.initial)
  const answer = (result: string | null) => {
    settle(item)
    item.resolve(result)
  }
  return (
    <Modal opened onClose={() => answer(null)} title={t('Unos')} zIndex={400} centered>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          answer(value)
        }}
      >
        <Stack gap="md">
          <TextInput label={<span className="prompt-label">{item.label}</span>} value={value} onChange={(event) => setValue(event.currentTarget.value)} data-autofocus />
          <Group justify="flex-end" gap="xs">
            <Button variant="default" onClick={() => answer(null)}>
              {t('Otkaži')}
            </Button>
            <Button type="submit" variant="filled">
              {t('U redu')}
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}

function ConfirmDialog({ item }: { item: Extract<Pending, { kind: 'confirm' }> }) {
  const answer = (result: boolean) => {
    settle(item)
    item.resolve(result)
  }
  return (
    <Modal opened onClose={() => answer(false)} title={t('Potvrda')} zIndex={400} centered>
      <Stack gap="md">
        <Text className="prompt-label">{item.label}</Text>
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={() => answer(false)}>
            {t('Otkaži')}
          </Button>
          <Button variant="filled" onClick={() => answer(true)} data-autofocus>
            {t('Potvrdi')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}

/** Prikazuje pitanje koje je na redu. Stoji jednom, u korenu aplikacije. */
export function PromptHost() {
  const items = useSyncExternalStore(subscribe, snapshot)
  const current = items[0]
  if (!current) return null
  return current.kind === 'ask' ? <AskDialog key={current.id} item={current} /> : <ConfirmDialog key={current.id} item={current} />
}
