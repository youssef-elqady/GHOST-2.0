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
  openRole: (role, options) => ipcRenderer.invoke('ghost:open-role', role, options),
  newWindow: () => ipcRenderer.invoke('ghost:new-window'),
  recheck: () => ipcRenderer.invoke('ghost:recheck'),
  retry: () => ipcRenderer.invoke('ghost:retry'),
  quit: () => ipcRenderer.invoke('ghost:quit'),
  closeWindow: () => ipcRenderer.invoke('ghost:close-window'),
  claimOpeningAudio: () => ipcRenderer.invoke('ghost:claim-opening-audio'),
  openLogs: () => ipcRenderer.invoke('ghost:open-logs'),
  onWindowFocus: (callback) => {
    const listener = () => callback()
    ipcRenderer.on('ghost:window-focus', listener)
    return () => ipcRenderer.removeListener('ghost:window-focus', listener)
  },
  onServices: (callback) => {
    const listener = (_event, state) => callback(state)
    ipcRenderer.on('ghost:services', listener)
    return () => ipcRenderer.removeListener('ghost:services', listener)
  }
})
