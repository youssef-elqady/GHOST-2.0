'use strict'

// The minimize tab is the shell's own page: it may only say "the hold finished".
const { contextBridge, ipcRenderer } = require('electron')

contextBridge.exposeInMainWorld('ghostMinimize', {
  done: () => ipcRenderer.send('ghost:staff-minimize')
})
