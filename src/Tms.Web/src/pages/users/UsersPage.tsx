import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Checkbox, Modal, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import type { Company, Permission, Role, UserInfo } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Field } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { locale, t } from '../../i18n'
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
  const companies = useQuery({ queryKey: ['companies'], queryFn: () => api<Company[]>('GET', '/companies') })
  const permissions = useQuery({ queryKey: ['permissions'], queryFn: () => api<Permission[]>('GET', '/permissions'), staleTime: Infinity })
  const [editingUser, setEditingUser] = useState<Partial<UserInfo> | null>(null)
  const [editingRole, setEditingRole] = useState<RoleDraft | null>(null)

  if (!users.data || !roles.data || !permissions.data)
    return (
      <>
        <PageHeader title={t('Korisnici i role')} />
        <PageState queries={[users, roles, permissions]} />
      </>
    )

  const all = permissions.data
  const userFields: Field[] = [
    { k: 'username', label: t('Korisničko ime *') },
    { k: 'firstName', label: t('Ime *') },
    { k: 'lastName', label: t('Prezime *') },
    { k: 'roleId', label: t('Uloga *'), type: 'select', required: true, options: () => roles.data.map((r) => [r.id, r.name]) },
    { k: 'companyId', label: t('Kompanija (samo za portal)'), hint: t('Kupac ili prevoznik: vidi samo portal i samo svoje podatke, bez obzira na ulogu. Prazno: zaposleni na terminalu.'), type: 'select', options: () => (companies.data ?? []).map((c) => [c.id, c.name]) },
    { k: 'password', type: 'password', label: editingUser?.id ? t('Nova lozinka (prazno = bez promene; korisnik je menja pri prvoj prijavi)') : t('Početna lozinka * (korisnik je menja pri prvoj prijavi)') },
    { k: 'cardSerial', label: t('Kartica za prijavu'), hint: t('Serijski broj koji čitač otkuca. Prazno: prijava samo lozinkom.') },
    { k: 'pin', type: 'password', label: t('PIN uz karticu'), hint: editingUser?.hasPin ? t('PIN postoji. Upišite nov samo ako ga menjate.') : t('4 do 8 cifara') },
    { k: 'active', label: t('Aktivan'), type: 'check' },
  ]
  const saveUser = async (values: Record<string, unknown>) => {
    const saved = await run(async () => (await (editingUser?.id ? api('PUT', '/users/' + editingUser.id, values) : api('POST', '/users', values))) ?? true, t('Sačuvano.'))
    if (saved) setEditingUser(null)
  }
  const saveRole = async (role: RoleDraft) => {
    const body = { name: role.name ?? '', description: role.description || null, permissions: role.permissions, version: role.version }
    const saved = await run(async () => (await (role.id ? api('PUT', '/roles/' + role.id, body) : api('POST', '/roles', body))) ?? true, t('Sačuvano.'))
    if (saved) setEditingRole(null)
  }
  const removeRole = (role: Role) =>
    run(async () => {
      if (!(await confirmAction(t('Obrisati ulogu {role}?', { role: role.name })))) throw new Cancelled()
      return api('DELETE', '/roles/' + role.id)
    }, t('Obrisano.'))
  const rights = (role: Role) => (role.permissions.length === all.length ? t('sva') : role.permissions.length ? role.permissions.map((key) => all.find((p) => p.key === key)?.description || key).join('; ') : t('samo čitanje'))

  return (
    <>
      <PageHeader
        title={t('Korisnici i role')}
        actions={
          <>
            <Button variant="filled" onClick={() => setEditingUser({ active: true, roleId: roles.data[0]?.id })}>
              {t('+ Korisnik')}
            </Button>
            <Button onClick={() => setEditingRole({ permissions: [] })}>{t('+ Uloga')}</Button>
          </>
        }
      />
      <div className="card">
        <h2>{t('Korisnici')}</h2>
        <DataTable<UserInfo>
          rows={users.data}
          rowKey={(u) => u.id}
          columns={[
            { title: t('Korisničko ime'), render: (u) => u.username },
            { title: t('Ime i prezime'), render: (u) => `${u.firstName} ${u.lastName}` },
            { title: t('Uloga'), render: (u) => (u.companyId ? <><Pill tone="info">{t('portal')}</Pill> {companies.data?.find((c) => c.id === u.companyId)?.name}</> : u.role) },
            { title: t('Stanje'), render: (u) => (u.active ? <Pill tone="ok">{t('aktivan')}</Pill> : <Pill>{t('neaktivan')}</Pill>) },
            { title: t('Poslednja prijava'), render: (u) => dt(u.lastLoginUtc) },
            { title: t('Lozinka'), render: (u) => (u.mustChangePassword ? <Pill tone="bad">{t('mora da je promeni')}</Pill> : u.passwordExpiresUtc ? t('važi do {date}', { date: new Date(u.passwordExpiresUtc).toLocaleDateString(locale()) }) : '–') },
            {
              title: '',
              render: (u) => (
                <ActionButton small label={t('Izmeni korisnika {username}', { username: u.username })} onClick={() => setEditingUser({ ...u })}>
                  {t('Izmeni')}
                </ActionButton>
              ),
            },
          ]}
        />
      </div>
      <div className="card">
        <h2>{t('Uloge')}</h2>
        <DataTable<Role>
          rows={roles.data}
          rowKey={(r) => r.id}
          columns={[
            { title: t('Naziv'), render: (r) => r.name },
            { title: t('Opis'), render: (r) => r.description || '–' },
            { title: t('Prava'), render: rights },
            {
              title: '',
              render: (r) => (
                <div className="row">
                  <ActionButton small label={t('Izmeni ulogu {role}', { role: r.name })} onClick={() => setEditingRole({ ...r, permissions: [...r.permissions] })}>
                    {t('Izmeni')}
                  </ActionButton>
                  <ActionButton small danger label={t('Obriši ulogu {role}', { role: r.name })} onClick={() => removeRole(r)}>
                    {t('Obriši')}
                  </ActionButton>
                </div>
              ),
            },
          ]}
        />
      </div>
      {editingUser && (
        <Modal opened onClose={() => setEditingUser(null)} size={1280} title={editingUser.id ? t('Korisnik {username}', { username: editingUser.username ?? '' }) : t('Novi korisnik')} yOffset={40}>
          <FieldForm fields={userFields} initial={editingUser} onSubmit={saveUser} />
        </Modal>
      )}
      {editingRole && (
        <Modal opened onClose={() => setEditingRole(null)} size={1280} title={editingRole.id ? t('Uloga {role}', { role: editingRole.name ?? '' }) : t('Nova uloga')} yOffset={40}>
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
        <TextInput label={t('Naziv *')} value={name} onChange={(e) => setName(e.currentTarget.value)} />
        <TextInput label={t('Opis')} value={description} onChange={(e) => setDescription(e.currentTarget.value)} />
      </div>
      <h3>{t('Prava')}</h3>
      <div className="checks">
        {permissions.map((p) => (
          <Checkbox key={p.key} label={p.description} checked={granted.has(p.key)} onChange={(e) => toggle(p.key, e.currentTarget.checked)} />
        ))}
      </div>
      <div className="row" style={{ marginTop: 16 }}>
        {/* Prava se šalju redom kojim ih servis navodi, ne redom kojim su štiklirana. */}
        <ActionButton primary onClick={() => onSave({ ...role, name, description, permissions: permissions.filter((p) => granted.has(p.key)).map((p) => p.key) })}>
          {t('Sačuvaj')}
        </ActionButton>
      </div>
    </div>
  )
}
