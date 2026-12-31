import { expect, type APIRequestContext, type Page } from '@playwright/test';

const staff = '/api/staff/v1';

export async function limitPageSize(page: Page, endpoint: RegExp, limit: number): Promise<void> {
  await page.route(endpoint, async (route) => {
    const url = new URL(route.request().url());
    url.searchParams.set('limit', String(limit));
    await route.fallback({ url: url.href });
  });
}

export async function claimJob(request: APIRequestContext, secret: string, jobId: string): Promise<string> {
  const claim = await request.post(`${staff}/manager/jobs/${jobId}/claims`, {
    headers: { Authorization: `Bearer ${secret}` },
  });
  expect(claim.status()).toBe(201);
  const { jobCredential } = (await claim.json()) as { jobCredential: string };
  return jobCredential;
}

export async function uploadArtifact(
  request: APIRequestContext,
  credential: string,
  kind: string,
  fileName: string,
  contentType: string,
  content: string,
): Promise<string> {
  const headers = { Authorization: `Bearer ${credential}` };
  const uploads = `${staff}/job/artifacts/uploads`;
  const data = Buffer.from(content);
  const upload = await request.post(uploads, {
    headers,
    data: { kind, fileName, contentType, sizeBytes: data.length },
  });
  expect(upload.status()).toBe(201);
  const { uploadId } = (await upload.json()) as { uploadId: string };
  expect(
    (
      await request.put(`${uploads}/${uploadId}/parts/1`, {
        headers: { ...headers, 'Content-Type': 'application/octet-stream' },
        data,
      })
    ).status(),
  ).toBe(204);
  expect((await request.post(`${uploads}/${uploadId}/complete`, { headers })).ok()).toBe(true);
  return uploadId;
}

export async function finishJob(request: APIRequestContext, credential: string, uploadId: string): Promise<void> {
  const outcome = await request.post(`${staff}/job/outcome`, {
    headers: { Authorization: `Bearer ${credential}` },
    data: { result: 'succeeded', artifactUploadIds: [uploadId] },
  });
  expect(outcome.ok()).toBe(true);
}
