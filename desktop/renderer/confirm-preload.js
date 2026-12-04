'use strict'

// The confirm window is the shell's own page: it may only report which button was
// pressed. Nothing else is exposed to it.
const { contextBridge, ipcRenderer } = require('electron')

contextBridge.exposeInMainWorld('ghostConfirm', {
  answer: (value) => ipcRenderer.send('ghost:staff-exit-answer', String(value))
})
