import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Checkbox, Modal, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import type { Permission, Role, UserInfo } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Field } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { PageHeader } from '../../layout/PageHeader'
import { dt } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'

type RoleDraft = Partial<Role> & { permissions: string[] }

/** Korisnici aplikacije i uloge sa pravima. Ekran vidi samo korisnik sa pravom upravljanja korisnicima. */
export function UsersPage() {
  const run = useRun()
  const users = useQuery({ queryKey: ['users'], queryFn: () => api<UserInfo[]>('GET', '/users') })
  const roles = useQuery({ queryKey: ['roles'], queryFn: () => api<Role[]>('GET', '/roles') })
  const permissions = useQuery({ queryKey: ['permissions'], queryFn: () => api<Permission[]>('GET', '/permissions'), staleTime: Infinity })
  const [editingUser, setEditingUser] = useState<Partial<UserInfo> | null>(null)
  const [editingRole, setEditingRole] = useState<RoleDraft | null>(null)

  if (!users.data || !roles.data || !permissions.data)
    return (
      <>
        <PageHeader title="Korisnici i role" />
        <PageState queries={[users, roles, permissions]} />
      </>
    )

  const all = permissions.data
  const userFields: Field[] = [
    { k: 'username', label: 'Korisničko ime *' },
    { k: 'firstName', label: 'Ime *' },
    { k: 'lastName', label: 'Prezime *' },
    { k: 'roleId', label: 'Uloga *', type: 'select', required: true, options: () => roles.data.map((r) => [r.id, r.name]) },
    { k: 'password', type: 'password', label: editingUser?.id ? 'Nova lozinka (prazno = bez promene; korisnik je menja pri prvoj prijavi)' : 'Početna lozinka * (korisnik je menja pri prvoj prijavi)' },
    { k: 'active', label: 'Aktivan', type: 'check' },
  ]
  const saveUser = async (values: Record<string, unknown>) => {
    const saved = await run(async () => (await (editingUser?.id ? api('PUT', '/users/' + editingUser.id, values) : api('POST', '/users', values))) ?? true, 'Sačuvano.')
    if (saved) setEditingUser(null)
  }
  const saveRole = async (role: RoleDraft) => {
    const body = { name: role.name ?? '', description: role.description || null, permissions: role.permissions, version: role.version }
    const saved = await run(async () => (await (role.id ? api('PUT', '/roles/' + role.id, body) : api('POST', '/roles', body))) ?? true, 'Sačuvano.')
    if (saved) setEditingRole(null)
  }
  const removeRole = (role: Role) =>
    run(async () => {
      if (!(await confirmAction(`Obrisati ulogu ${role.name}?`))) throw new Cancelled()
      return api('DELETE', '/roles/' + role.id)
    }, 'Obrisano.')
  const rights = (role: Role) => (role.permissions.length === all.length ? 'sva' : role.permissions.length ? role.permissions.map((key) => all.find((p) => p.key === key)?.description || key).join('; ') : 'samo čitanje')

  return (
    <>
      <PageHeader
        title="Korisnici i role"
        actions={
          <>
            <Button variant="filled" onClick={() => setEditingUser({ active: true, roleId: roles.data[0]?.id })}>
              + Korisnik
            </Button>
            <Button onClick={() => setEditingRole({ permissions: [] })}>+ Uloga</Button>
          </>
        }
      />
      <div className="card">
        <h2>Korisnici</h2>
        <DataTable<UserInfo>
          rows={users.data}
          rowKey={(u) => u.id}
          columns={[
            { title: 'Korisničko ime', render: (u) => u.username },
            { title: 'Ime i prezime', render: (u) => `${u.firstName} ${u.lastName}` },
            { title: 'Uloga', render: (u) => u.role },
            { title: 'Stanje', render: (u) => (u.active ? <Pill tone="ok">aktivan</Pill> : <Pill>neaktivan</Pill>) },
            { title: 'Poslednja prijava', render: (u) => dt(u.lastLoginUtc) },
            { title: 'Lozinka', render: (u) => (u.mustChangePassword ? <Pill tone="bad">mora da je promeni</Pill> : u.passwordExpiresUtc ? `važi do ${new Date(u.passwordExpiresUtc).toLocaleDateString('sr-Latn-RS')}` : '–') },
            {
              title: '',
              render: (u) => (
                <ActionButton small label={`Izmeni korisnika ${u.username}`} onClick={() => setEditingUser({ ...u })}>
                  Izmeni
                </ActionButton>
              ),
            },
          ]}
        />
      </div>
      <div className="card">
        <h2>Uloge</h2>
        <DataTable<Role>
          rows={roles.data}
          rowKey={(r) => r.id}
          columns={[
            { title: 'Naziv', render: (r) => r.name },
            { title: 'Opis', render: (r) => r.description || '–' },
            { title: 'Prava', render: rights },
            {
              title: '',
              render: (r) => (
                <div className="row">
                  <ActionButton small label={`Izmeni ulogu ${r.name}`} onClick={() => setEditingRole({ ...r, permissions: [...r.permissions] })}>
                    Izmeni
                  </ActionButton>
                  <ActionButton small danger label={`Obriši ulogu ${r.name}`} onClick={() => removeRole(r)}>
                    Obriši
                  </ActionButton>
                </div>
              ),
            },
          ]}
        />
      </div>
      {editingUser && (
        <Modal opened onClose={() => setEditingUser(null)} size={1280} title={editingUser.id ? `Korisnik ${editingUser.username}` : 'Novi korisnik'} yOffset={40}>
          <FieldForm fields={userFields} initial={editingUser} onSubmit={saveUser} />
        </Modal>
      )}
      {editingRole && (
        <Modal opened onClose={() => setEditingRole(null)} size={1280} title={editingRole.id ? `Uloga ${editingRole.name}` : 'Nova uloga'} yOffset={40}>
          <RoleForm role={editingRole} permissions={all} onSave={saveRole} />
        </Modal>
      )}
    </>
  )
}

/** Naziv, opis i prava uloge. Uloga bez prava može samo da čita. */
function RoleForm({ role, permissions, onSave }: { role: RoleDraft; permissions: Permission[]; onSave: (role: RoleDraft) => Promise<void> }) {
  const [name, setName] = useState(role.name ?? '')
  const [description, setDescription] = useState(role.description ?? '')
  const [granted, setGranted] = useState(() => new Set(role.permissions))
  const toggle = (key: string, on: boolean) =>
    setGranted((current) => {
      const next = new Set(current)
      if (on) next.add(key)
      else next.delete(key)
      return next
    })
  return (
    <div>
      <div className="grid g2">
        <TextInput label="Naziv *" value={name} onChange={(e) => setName(e.currentTarget.value)} />
        <TextInput label="Opis" value={description} onChange={(e) => setDescription(e.currentTarget.value)} />
      </div>
      <h3>Prava</h3>
      <div className="checks">
        {permissions.map((p) => (
          <Checkbox key={p.key} label={p.description} checked={granted.has(p.key)} onChange={(e) => toggle(p.key, e.currentTarget.checked)} />
        ))}
      </div>
      <div className="row" style={{ marginTop: 16 }}>
        {/* Prava se šalju redom kojim ih servis navodi, ne redom kojim su štiklirana. */}
        <ActionButton primary onClick={() => onSave({ ...role, name, description, permissions: permissions.filter((p) => granted.has(p.key)).map((p) => p.key) })}>
          Sačuvaj
        </ActionButton>
      </div>
    </div>
  )
}
