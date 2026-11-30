'use strict'

/**
 * Minimal bridge between the GHOST pages and the desktop shell.
 * The pages themselves stay plain web pages: nothing here exposes Node, the file
 * system or the shell to them, and the shell never touches money data.
 */

const { contextBridge, ipcRenderer } = require('electron')

const isDesktop = true

contextBridge.exposeInMainWorld('ghostDesktop', {
  isDesktop,
  platform: process.platform,
  state: () => ipcRenderer.invoke('ghost:state'),
  openRole: (role) => ipcRenderer.invoke('ghost:open-role', role),
  recheck: () => ipcRenderer.invoke('ghost:recheck'),
  retry: () => ipcRenderer.invoke('ghost:retry'),
  quit: () => ipcRenderer.invoke('ghost:quit'),
  closeWindow: () => ipcRenderer.invoke('ghost:close-window'),
  openLogs: () => ipcRenderer.invoke('ghost:open-logs'),
  onServices: (callback) => {
    const listener = (_event, state) => callback(state)
    ipcRenderer.on('ghost:services', listener)
    return () => ipcRenderer.removeListener('ghost:services', listener)
  }
})
