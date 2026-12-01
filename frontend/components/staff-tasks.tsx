'use client'

import { useCallback, useEffect, useState } from 'react'
import { CheckCircle2 } from 'lucide-react'
import { dueLabel, listTasks, markTaskDone, type TaskRow } from '@/lib/api-tasks'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'

/** "مهامي": the jobs the Admin gave to this staff member. Shows nothing at all when there are none. */
export function StaffTasks({ token }: { token: string }) {
  const [tasks, setTasks] = useState<TaskRow[]>([])
  const [busyId, setBusyId] = useState<string | null>(null)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()

  const refresh = useCallback(async () => {
    try { setTasks(await listTasks(token)); setError('') } catch { /* keep the last list */ }
  }, [token])

  useEffect(() => {
    const first = window.setTimeout(() => void refresh(), 0)
    const timer = window.setInterval(() => { if (document.visibilityState === 'visible') void refresh() }, 120_000)
    return () => { window.clearTimeout(first); window.clearInterval(timer) }
  }, [refresh])

  async function done(id: string) {
    setBusyId(id); setError(''); setErrorDetails(undefined)
    try { await markTaskDone(token, id, null); await refresh() }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر تسجيل المهمة.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setBusyId(null) }
  }

  if (tasks.length === 0 && !error) return null
  return (
    <section className="staff-tasks" aria-label="مهامي" data-testid="staff-tasks">
      <h2>مهامي <b>{tasks.length}</b></h2>
      {error && <p className="staff-tasks-error">{error}<ErrorDetails text={errorDetails} /></p>}
      <ul>
        {tasks.map((t) => {
          const due = dueLabel(t.dueDate)
          return <li key={t.id}>
            <div><strong>{t.title}</strong>{t.details && <p>{t.details}</p>}{due && <small className={due.late ? 'late' : ''}>{due.text}</small>}</div>
            <button type="button" onClick={() => done(t.id)} disabled={busyId === t.id} data-testid="task-done"><CheckCircle2 size={16} aria-hidden="true" /> تم</button>
          </li>
        })}
      </ul>
    </section>
  )
}
