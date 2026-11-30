/** Raw server text is opt-in diagnostic data, never the main message. */
export class ServerMessageError extends Error {
  readonly rawMessage: string
  readonly status: number
  constructor(message: string, rawMessage: string, status: number) {
    super(message)
    this.name = 'ServerMessageError'
    this.rawMessage = rawMessage
    this.status = status
  }
}

export function rawErrorDetails(error: unknown): string | undefined {
  return error instanceof ServerMessageError ? error.rawMessage : undefined
}
