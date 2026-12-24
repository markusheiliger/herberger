import { spawn } from 'node:child_process';
import { performance } from 'node:perf_hooks';

const budgetMs = 2000;
const caFile = process.env.NODE_EXTRA_CA_CERTS;
if (!caFile) {
  throw new Error('Set NODE_EXTRA_CA_CERTS to the performance stamp certificate.');
}
const base = new URL(process.env.HERBERGER_URL);
const playback = new URL(process.argv[2]);
if (playback.origin !== base.origin || !/^\/api\/client\/v1\/videos\/[0-9a-f-]+\/playback$/i.test(playback.pathname)) {
  throw new Error('Expected an accepted video on the performance stamp.');
}

const signIn = await fetch(new URL('/api/client/v1/auth/token', base), {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({
    email: process.env.HERBERGER_ADMIN_EMAIL,
    password: process.env.HERBERGER_ADMIN_PASSWORD,
  }),
  signal: AbortSignal.timeout(10_000),
});
if (!signIn.ok) {
  throw new Error(`Client sign-in failed (HTTP ${signIn.status}).`);
}
const { accessToken } = await signIn.json();
if (typeof accessToken !== 'string' || accessToken.length === 0) {
  throw new Error('Client sign-in did not return an access token.');
}

function firstFrame(seekArgs) {
  return new Promise((resolve, reject) => {
    const start = performance.now();
    const player = spawn('ffmpeg', [
      '-nostdin', '-v', 'error', ...seekArgs,
      '-tls_verify', '1', '-ca_file', caFile,
      '-headers', `Authorization: Bearer ${accessToken}\r\n`,
      '-i', playback.href, '-map', '0:v:0', '-frames:v', '1', '-an',
      '-pix_fmt', 'yuv420p', '-threads', '1', '-f', 'rawvideo', 'pipe:1',
    ], { stdio: ['ignore', 'pipe', 'ignore'], timeout: 10_000, killSignal: 'SIGKILL' });
    let bytes = 0;
    let elapsed;
    player.stdout.on('data', (buffer) => {
      bytes += buffer.length;
      // Wait for the entire decoded 640x360 YUV 4:2:0 frame, not the first output chunk.
      if (elapsed === undefined && bytes >= 640 * 360 * 3 / 2) {
        elapsed = performance.now() - start;
      }
    });
    player.once('error', reject);
    player.once('close', (code, signal) => {
      if (code !== 0 || elapsed === undefined) {
        reject(new Error(`The test player did not decode a frame (exit ${code ?? signal}, ${bytes} bytes).`));
      } else {
        resolve(elapsed);
      }
    });
  });
}

for (const [label, args] of [['Initial playback', []], ['Playback after seeking to 7 s', ['-ss', '7']]]) {
  try {
    const elapsed = await firstFrame(args);
    console.log(`${label}: ${elapsed.toFixed(0)} ms to a playable frame (budget ${budgetMs} ms).`);
    if (elapsed > budgetMs) {
      process.exitCode = 1;
    }
  } catch (error) {
    console.error(`${label}: ${error.message}`);
    process.exitCode = 1;
  }
}
