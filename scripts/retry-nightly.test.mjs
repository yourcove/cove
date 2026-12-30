import assert from 'node:assert/strict';
import test from 'node:test';
import { retryNightly } from './retry-nightly.mjs';

function requests({ run = {}, job = {}, latest = {}, other = 'success', annotation } = {}) {
  const nightly = {
    id: 42, run_attempt: 1, head_branch: 'main', path: '.github/workflows/nightly.yml',
    event: 'schedule', conclusion: 'failure', ...run,
  };
  const mac = {
    id: 123, name: 'build-native (macos-26, osx-arm64, cove-osx-arm64, .tar.gz)',
    labels: ['macos-26'], conclusion: 'cancelled', runner_id: 0, runner_name: '', steps: [], ...job,
  };
  const responses = {
    [`actions/runs/42/attempts/${nightly.run_attempt}/jobs?per_page=100`]: {
      total_count: 3, jobs: [mac, { conclusion: other }, { conclusion: 'skipped' }],
    },
    'check-runs/123/annotations': [
      { message: annotation ?? 'The job was not acquired by Runner of type hosted even after multiple attempts' },
    ],
    'actions/workflows/nightly.yml/runs?branch=main&per_page=1': { workflow_runs: [{ ...nightly, ...latest }] },
  };
  const posts = [];
  retryNightly(nightly, (path, method) => {
    if (method === 'POST') return posts.push(path);
    assert.ok(Object.hasOwn(responses, path), path);
    return responses[path];
  });
  return posts;
}

test('retry only the macOS job after the first two acquisition failures', () => {
  for (const run_attempt of [1, 2])
    assert.deepEqual(requests({ run: { run_attempt } }), ['actions/jobs/123/rerun']);
});

for (const [reason, changes] of Object.entries({
  'attempt limit reached': { run: { run_attempt: 3 } },
  'manual dispatch': { run: { event: 'workflow_dispatch' } },
  'cancelled workflow': { run: { conclusion: 'cancelled' } },
  'manual cancellation': { annotation: 'The operation was canceled.' },
  'capacity warning alone': { annotation: 'Due to capacity constraints, jobs may experience longer queue times.' },
  'runner assigned': { job: { runner_id: 567 } },
  'steps started': { job: { steps: [{ name: 'Set up job' }] } },
  'build failed': { job: { conclusion: 'failure' } },
  'another platform': { job: { labels: ['windows-2025'] } },
  'another failure': { other: 'failure' },
  'newer nightly': { latest: { id: 43 } },
  'already retried': { latest: { run_attempt: 2 } },
  'retry in progress': { latest: { conclusion: null } },
})) {
  test(`skip when ${reason}`, () => assert.deepEqual(requests(changes), []));
}
