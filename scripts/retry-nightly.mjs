import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

export function retryNightly(run, api) {
  if (run.path !== '.github/workflows/nightly.yml' || run.event !== 'schedule'
      || run.conclusion !== 'failure' || ![1, 2].includes(run.run_attempt))
    return 'Skipping ineligible nightly run.';

  const { jobs, total_count } = api(`actions/runs/${run.id}/attempts/${run.run_attempt}/jobs?per_page=100`);
  const failures = jobs.filter(job => !['success', 'skipped'].includes(job.conclusion));
  if (jobs.length !== total_count || failures.length !== 1)
    return 'Could not isolate a single unsuccessful job.';

  const [job] = failures;
  if (job.conclusion !== 'cancelled' || !job.name.startsWith('build-native (macos-')
      || !job.labels.some(label => label.startsWith('macos-'))
      || job.runner_id || job.runner_name || job.steps?.length !== 0)
    return 'The job was not an unassigned macOS build.';

  const annotations = api(`check-runs/${job.id}/annotations`);
  if (!annotations.some(({ message }) => message.includes('The job was not acquired by Runner of type hosted')))
    return 'GitHub did not report a hosted runner acquisition failure.';

  // A manual retry or a newer nightly may have started since the completion event.
  const { workflow_runs: [latest] } = api(`actions/workflows/nightly.yml/runs?branch=${encodeURIComponent(run.head_branch)}&per_page=1`);
  if (latest?.id !== run.id || latest.run_attempt !== run.run_attempt || latest.conclusion !== 'failure')
    return 'This attempt is no longer the latest failed nightly.';

  api(`actions/jobs/${job.id}/rerun`, 'POST');
  return `Requested nightly attempt ${run.run_attempt + 1} of 3 for job ${job.id} and its dependents.`;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const event = JSON.parse(readFileSync(process.env.GITHUB_EVENT_PATH, 'utf8'));
  console.log(retryNightly(event.workflow_run, (path, method = 'GET') => {
    const result = execFileSync('gh', ['api', '--method', method, `repos/${process.env.GITHUB_REPOSITORY}/${path}`],
      { encoding: 'utf8' });
    if (method === 'GET') return JSON.parse(result);
  }));
}
