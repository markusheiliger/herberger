import { createServer, type AddressInfo, type Server, type Socket } from 'node:net';

export interface CapturedMail {
  to: string[];
  data: string;
}

/** Captures email for tests, with a reserved recipient domain that simulates a temporary outage. */
export class SmtpCapture {
  readonly messages: CapturedMail[] = [];
  private readonly server: Server;

  private constructor(server: Server) {
    this.server = server;
  }

  static async start(): Promise<SmtpCapture> {
    const sockets: { capture?: SmtpCapture } = {};
    const server = createServer((socket) => sockets.capture?.handle(socket));
    const capture = new SmtpCapture(server);
    sockets.capture = capture;
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    return capture;
  }

  get port(): number {
    return (this.server.address() as AddressInfo).port;
  }

  async stop(): Promise<void> {
    await new Promise<void>((resolve) => this.server.close(() => resolve()));
  }

  /** Waits for a message to the recipient and returns the token of the link with the given path prefix. */
  async waitForLink(recipient: string, pathPrefix: string, timeoutMs = 60_000): Promise<string> {
    const deadline = Date.now() + timeoutMs;
    const pattern = new RegExp(`${pathPrefix}/([A-Za-z0-9_\\-~.%]+)`);
    while (Date.now() < deadline) {
      for (const message of this.messages) {
        if (message.to.some((to) => to.toLowerCase() === recipient.toLowerCase())) {
          const match = pattern.exec(decodeQuotedPrintable(message.data));
          if (match?.[1] !== undefined) {
            return decodeURIComponent(match[1]);
          }
        }
      }
      await new Promise((resolve) => setTimeout(resolve, 250));
    }
    throw new Error(`No email to ${recipient} with a ${pathPrefix} link arrived within ${timeoutMs} ms.`);
  }

  private handle(socket: Socket): void {
    let buffer = '';
    let inData = false;
    let current: CapturedMail = { to: [], data: '' };
    socket.setEncoding('utf8');
    socket.write('220 localhost SMTP capture\r\n');
    socket.on('data', (chunk: string) => {
      buffer += chunk;
      for (;;) {
        if (inData) {
          const end = buffer.indexOf('\r\n.\r\n');
          if (end < 0) {
            return;
          }
          current.data = buffer.slice(0, end);
          buffer = buffer.slice(end + 5);
          inData = false;
          this.messages.push(current);
          current = { to: [], data: '' };
          socket.write('250 OK\r\n');
          continue;
        }
        const lineEnd = buffer.indexOf('\r\n');
        if (lineEnd < 0) {
          return;
        }
        const line = buffer.slice(0, lineEnd);
        buffer = buffer.slice(lineEnd + 2);
        const verb = line.slice(0, 4).toUpperCase();
        if (verb === 'EHLO') {
          socket.write('250-localhost\r\n250 8BITMIME\r\n');
        } else if (verb === 'HELO' || verb === 'MAIL' || verb === 'RSET' || verb === 'NOOP') {
          socket.write('250 OK\r\n');
        } else if (verb === 'RCPT') {
          const address = /<([^>]+)>/.exec(line)?.[1];
          if (address?.endsWith('@smtp-unavailable.example.org')) {
            socket.write('451 Mail service temporarily unavailable\r\n');
            continue;
          }
          if (address !== undefined) {
            current.to.push(address);
          }
          socket.write('250 OK\r\n');
        } else if (verb === 'DATA') {
          inData = true;
          socket.write('354 End data with <CR><LF>.<CR><LF>\r\n');
        } else if (verb === 'QUIT') {
          socket.end('221 Bye\r\n');
          return;
        } else {
          socket.write('502 Command not implemented\r\n');
        }
      }
    });
    socket.on('error', () => undefined);
  }
}

function decodeQuotedPrintable(text: string): string {
  return text
    .replace(/=\r?\n/g, '')
    .replace(/=([0-9A-F]{2})/g, (_, hex: string) => String.fromCharCode(parseInt(hex, 16)));
}
