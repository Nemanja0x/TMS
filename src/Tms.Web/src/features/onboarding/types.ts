// Oblici odgovora servisa za postavljanje i obuku.
export type SetupIssue = { key: string; text: string; route: string; blocks: boolean; maySkip: boolean }
export type SkippedIssue = { id: number; version: number; text: string; reason: string; by: string | null; atUtc: string }
export type SetupStep = { key: string; title: string; why: string; route: string; state: 'Missing' | 'Partial' | 'Done'; facts: string[]; issues: SetupIssue[]; skipped: SkippedIssue[] }
export type SetupOverview = { steps: SetupStep[]; done: number; next: string | null }

export type ImportColumn = { header: string; field: string | null; certain: boolean; unit: string | null; samples: string[] }
export type ImportColumns = { kind: string; columns: ImportColumn[]; missing: string[]; rows: number }

export type CompareRow = { day: string; number: string; goods: string; direction: 'Dispatch' | 'Receipt'; legacyL: number; tmsL15: number; difference: number; state: 'Match' | 'Explained' | 'Open'; explanation: string; shipmentId: number | null }
export type CompareTotal = { day: string; goods: string; direction: 'Dispatch' | 'Receipt'; legacyL: number; tmsL15: number; difference: number; open: number }
export type Comparison = { legacyRows: number; matched: number; explained: number; open: number; totals: CompareTotal[]; rows: CompareRow[] }

export type CutoverItem = { key: string; title: string; why: string; automatic: boolean; holds: boolean | null; evidence: string | null; confirmed: boolean; by: string | null; atUtc: string | null; note: string | null; id: number; version: number; own: boolean }
export type CutoverView = { items: CutoverItem[]; ready: boolean }

export type Guide = { id: string; role: string; route: string; title: string; when: string; steps: string[]; watch: string }

export type TrainingStatus = 'Running' | 'Passed' | 'Failed' | 'Abandoned'
export type TrainingStep = { key: string; text: string; hint: string | null; route: string; guide: string; done: boolean; hintUsed: boolean }
export type TrainingCurrent = { runId: number; exercise: string; title: string; task: string; steps: TrainingStep[]; mistakes: string[]; score: number; complete: boolean; shipmentId: number }
export type ExerciseInfo = { key: string; title: string; about: string; minutes: number; steps: number; bestScore: number | null; passed: boolean; passedUtc: string | null }
export type TrainingRun = { id: number; exercise: string; title: string; person: string; status: TrainingStatus; startedUtc: string; finishedUtc: string | null; score: number; steps: number; stepsDone: number; mistakes: string[]; advice: { text: string; guide: string | null }[] }
export type TrainingOverview = { refusal: string | null; exercises: ExerciseInfo[]; runningId: number | null; runs: TrainingRun[] }
