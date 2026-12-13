import test from 'node:test'
import assert from 'node:assert/strict'
import { backupNoteLabel } from '../lib/labels.ts'
import { translateServerMessage } from '../lib/server-messages.ts'

test('a missing BACKUP DATABASE permission is named in Arabic', () => {
  const text = backupNoteLabel('BACKUP_PERMISSION:BACKUP DATABASE — BACKUP DATABASE permission denied in database GHOST.')
  assert.match(text, /BACKUP DATABASE/)
  assert.match(text, /صلاحية/)
})

test('a missing CREATE DATABASE permission names the permission the restore needs', () => {
  const text = backupNoteLabel('BACKUP_PERMISSION:CREATE DATABASE — CREATE DATABASE permission denied in database master.')
  // The permission the server actually withholds is the server-level one, so that is the name the admin is given.
  assert.match(text, /CREATE ANY DATABASE/)
  assert.match(text, /GRANT CREATE ANY DATABASE TO/)
  assert.match(text, /صلاحية/)
})

test('a folder SQL Server cannot write says so instead of blaming a permission', () => {
  const text = backupNoteLabel("BACKUP_FOLDER:SQL Server cannot write the backup folder — Cannot open backup device. Operating system error 5(Access is denied.)")
  assert.match(text, /مجلد النسخ/)
  assert.doesNotMatch(text, /BACKUP DATABASE/)
})

test('a disk without room says so, and says what the rehearsal costs in space', () => {
  const text = backupNoteLabel('BACKUP_SPACE:The disk cannot hold it — Operating system error 112(There is not enough space on the disk.).')
  assert.match(text, /مساحة/)
  assert.match(text, /اختبار الاستعادة/)
})

test('a corrupt file says the file is not a usable backup', () => {
  assert.match(backupNoteLabel('BACKUP_FILE: — The media family on device is incorrectly formed.'), /مش نسخة سليمة/)
})

test('the external copy on the same drive is refused in the admin words', () => {
  assert.match(backupNoteLabel('Failed: SAME_VOLUME: The external copy is on the same drive as the backup folder (C:\\).'), /نفس الهارد/)
})

test('a rehearsal target problem keeps the server detail after the Arabic sentence', () => {
  const text = backupNoteLabel('RESTORE_TARGET: There is no verified backup to rehearse yet. Run a backup first.')
  assert.match(text, /اختبار الاستعادة/)
  assert.match(text, /no verified backup/)
})

test('an unknown note is shown as it came, never swallowed', () => {
  assert.equal(backupNoteLabel('There is not enough space on the disk.'), 'There is not enough space on the disk.')
  assert.equal(backupNoteLabel(''), '')
  assert.equal(backupNoteLabel(null), '')
})

test('the failure toast goes through the same Arabic text as the note column', () => {
  assert.match(translateServerMessage('Backup failed: BACKUP_PERMISSION:BACKUP DATABASE — denied') ?? '', /صلاحية/)
  assert.match(translateServerMessage('BACKUP_PERMISSION:CREATE DATABASE — denied') ?? '', /CREATE ANY DATABASE/)
  assert.equal(translateServerMessage('Something else entirely'), null)
})

test('a landed external copy reads in Arabic, never as the English word Copied', () => {
  const text = backupNoteLabel('COPIED')
  assert.match(text, /نسخة خارجية/)
  assert.doesNotMatch(text, /Copied/)
})
