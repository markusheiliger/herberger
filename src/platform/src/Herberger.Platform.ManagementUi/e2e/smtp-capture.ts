import { appendFileSync, readFileSync, writeFileSync } from 'node:fs';
import { createServer, type AddressInfo, type Server, type Socket } from 'node:net';

export interface CapturedMail {
  to: string[];
  data: string;
}

/** A minimal SMTP server that accepts every message and keeps it, so tests can read invitation links. */
export class SmtpCapture {
  private readonly server: Server;

  private constructor(
    server: Server,
    private readonly mailbox: string,
  ) {
    this.server = server;
  }

  static async start(mailbox: string): Promise<SmtpCapture> {
    writeFileSync(mailbox, '', { mode: 0o600 });
    const sockets: { capture?: SmtpCapture } = {};
    const server = createServer((socket) => sockets.capture?.handle(socket));
    const capture = new SmtpCapture(server, mailbox);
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
          appendFileSync(this.mailbox, `${JSON.stringify(current)}\n`);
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

/** Reads the fixture's private mailbox from either global setup or a Playwright worker. */
export async function waitForLink(recipient: string, pathPrefix: string, timeoutMs = 60_000): Promise<string> {
  const mailbox = process.env.HERBERGER_E2E_MAILBOX;
  if (!mailbox) {
    throw new Error('The end-to-end fixture mailbox is not configured.');
  }
  const deadline = Date.now() + timeoutMs;
  const pattern = new RegExp(`${pathPrefix}/([A-Za-z0-9_\\-~.%]+)`);
  while (Date.now() < deadline) {
    // Drop the last line, which may still be getting appended by the SMTP capture process.
    for (const line of readFileSync(mailbox, 'utf8').split('\n').slice(0, -1)) {
      const message = JSON.parse(line) as CapturedMail;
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

function decodeQuotedPrintable(text: string): string {
  return text
    .replace(/=\r?\n/g, '')
    .replace(/=([0-9A-F]{2})/g, (_, hex: string) => String.fromCharCode(parseInt(hex, 16)));
}
