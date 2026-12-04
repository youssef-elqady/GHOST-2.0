/**
 * Who a handwritten debt belongs to (owner, 4 Dec 2026): a person picked from the people already on the system, or a name
 * that is not there yet and becomes a new person. The request carries the person's id whenever there is one, because the
 * id is what makes everything one person owes add up; a typed name alone would make a second, separate person.
 */
export type DebtPerson = { kind: 'customer' | 'worker'; id: string; name: string }

export type DebtPersonRequest = { debtorName: string; customerId: string | null; workerId: string | null }

export function debtPersonRequest(person: DebtPerson | null, newName: string): DebtPersonRequest {
  if (person) {
    return {
      debtorName: person.name,
      customerId: person.kind === 'customer' ? person.id : null,
      workerId: person.kind === 'worker' ? person.id : null,
    }
  }
  return { debtorName: newName.trim(), customerId: null, workerId: null }
}
