// Run from master, including when backfilling a release that predates this workflow.
import { execFileSync, spawnSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setTimeout as wait } from 'node:timers/promises';

const repo = 'Escape-From-Duckov-Coop-Mod-Preview-Fork';
const source = 'Ren-Pen/' + repo;
const target = 'xiaozhengyu/' + repo;
const remote = 'https://gitee.com/' + target + '.git';
const api = 'https://gitee.com/api/v5/repos/' + target + '/releases';
const { RELEASE_TAG: tag, GITEE_SYNC_TOKEN: token, GH_TOKEN } = process.env;
const dryRun = process.env.DRY_RUN === 'true';
const ref = 'refs/tags/' + tag;

function check(condition, message) {
  if (!condition) throw new Error(message);
}

function git(...args) {
  return execFileSync('git', args, {
    encoding: 'utf8', timeout: 120000, env: { ...process.env, GIT_TERMINAL_PROMPT: '0' }
  }).trim();
}

function push(refspec) {
  if (dryRun) return;
  // Ask Git to read the secret from the environment only for this HTTPS push.
  const helper = 'foo() { if [ "$1" = get ]; then printf "%s\\n" "username=xiaozhengyu" "password=$GITEE_SYNC_TOKEN"; fi; }; foo';
  git('-c', 'credential.helper=', '-c', 'credential.helper=!' + helper,
    '-c', 'http.followRedirects=false', 'push', '--no-follow-tags', remote, refspec);
}

function remoteRef(name) {
  const refs = git('ls-remote', remote, name, name + '^{}').split('\n');
  const match = suffix => refs.find(line => line.endsWith('\t' + name + suffix))?.split('\t')[0];
  return match('^{}') || match('');
}

function syncReadme() {
  const old = remoteRef('refs/heads/master');
  const docs = git('log', '-1', '--format=%H', '--', 'README.md', 'README_EN.md');
  if (old === docs) return;
  check(old && docs, 'Missing master or README commit');
  git('merge-base', '--is-ancestor', old, docs);
  const paths = git('log', '--format=', '--name-only', old + '..' + docs).split('\n').filter(Boolean);
  check(paths.length && paths.every(path => ['README.md', 'README_EN.md'].includes(path)),
    'Gitee master needs more than README changes. Sync the branch separately.');
  push(docs + ':refs/heads/master');
  if (!dryRun) check(remoteRef('refs/heads/master') === docs, 'Gitee master did not advance');
  console.log('README commit:', docs);
}

// Opt in at the tip with a "Gitee-Master-From: <full SHA>" commit trailer.
// A mirror-only fix may follow the release, but never include unreleased mod changes.
function syncReleaseBranch(sha) {
  const head = git('rev-parse', 'HEAD');
  const from = git('show', '-s', '--format=%(trailers:key=Gitee-Master-From,valueonly)', head);
  if (!from) return;
  if (sha !== head && git('diff', '--name-only', sha, head) !== '.github/scripts/sync-gitee.mjs') return;
  const branch = 'refs/heads/master';
  const current = remoteRef(branch);
  if (current === head) return;
  check(/^[0-9a-f]{40}$/.test(from) && current === from, 'Unexpected Gitee master. Nothing overwritten.');
  git('merge-base', '--is-ancestor', from, head);
  push(head + ':' + branch);
  if (!dryRun) check(remoteRef(branch) === head, 'Gitee master did not advance');
  console.log('Gitee master:', head);
}

// Public reads need no Gitee credential. Never follow a redirect with a secret in the body.
async function gitee(path, method = 'GET', fields) {
  let body;
  if (fields) {
    const form = new URLSearchParams(fields);
    form.set('access_token', token);
    body = form;
  }
  const res = await fetch(api + path, { method, body, redirect: 'error', signal: AbortSignal.timeout(120000) });
  if (res.status === 404 && method === 'GET' && path.startsWith('/tags/')) return null;
  check(res.ok, 'Gitee ' + method + ' ' + path + ' returned HTTP ' + res.status);
  return res.json(); // A missing release can also be HTTP 200 with JSON null.
}

// Use a streaming multipart upload with a separate timeout for the ZIP.
// Read the token on stdin, keep it out of arguments and do not follow redirects.
function uploadZip(path, name, zip) {
  const temp = join(tmpdir(), randomUUID() + '.zip');
  writeFileSync(temp, zip, { flag: 'wx', mode: 0o600 });
  try {
    const upload = spawnSync('curl', [
      '--disable', '--silent', '--show-error', '--http1.1', '--proto', '=https',
      '--connect-timeout', '20', '--max-time', '480', '--speed-limit', '1024', '--speed-time', '90',
      '--header', 'Expect:', '--form', 'access_token=<-',
      '--form', 'file=@' + temp + ';filename=' + name + ';type=application/zip',
      '--output', '/dev/null', '--write-out', '%{http_code} %{size_upload} %{time_total}',
      api + path
    ], { input: token, encoding: 'utf8', timeout: 490000 });
    const [code, bytes, seconds] = (upload.stdout || '').trim().split(' ');
    console.log('Gitee upload: HTTP', code, 'bytes', bytes, 'seconds', seconds);
    check(upload.status === 0 && /^2[0-9]{2}$/.test(code), 'Gitee upload failed, curl exit ' + upload.status);
  } finally {
    rmSync(temp, { force: true });
  }
}

async function verifiedZip(url, asset) {
  const response = await fetch(url, { signal: AbortSignal.timeout(120000) });
  check(response.ok, 'ZIP download returned HTTP ' + response.status);
  const data = Buffer.from(await response.arrayBuffer());
  const digest = 'sha256:' + createHash('sha256').update(data).digest('hex');
  check(data.length === asset.size && digest === asset.digest, 'ZIP size or SHA-256 mismatch');
  return data;
}

async function main() {
  check(/^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/.test(tag || ''), 'Invalid release tag');
  check(dryRun || token, 'Missing GITEE_SYNC_TOKEN');
  const sha = git('rev-parse', '--verify', ref + '^{commit}');
  git('merge-base', '--is-ancestor', sha, 'HEAD');
  const response = await fetch('https://api.github.com/repos/' + source + '/releases/tags/' + tag, {
    headers: GH_TOKEN ? { Authorization: 'Bearer ' + GH_TOKEN } : {},
    redirect: 'error', signal: AbortSignal.timeout(30000)
  });
  check(response.ok, 'GitHub release lookup returned HTTP ' + response.status);
  const release = await response.json();
  check(!release.draft && release.tag_name === tag, 'Expected a published release');
  const zips = release.assets.filter(a => a.name.endsWith('.zip'));
  check(zips.length === 1, 'Expected one mod ZIP. Re-run after uploading the release asset.');
  const [asset] = zips;
  check(asset.state === 'uploaded' && /^[A-Za-z0-9._-]+\.zip$/.test(asset.name) &&
    asset.size > 0 && asset.size <= 100000000 && asset.digest, 'Invalid or oversized ZIP');
  const url = 'https://github.com/' + source + '/releases/download/' + tag + '/' + asset.name;
  const zip = await verifiedZip(url, asset);
  console.log('GitHub:', tag, sha, asset.name, asset.digest);

  const existingTag = remoteRef(ref);
  check(!existingTag || existingTag === sha, 'Gitee tag points to another commit. Nothing overwritten.');
  let mirror = await gitee('/tags/' + tag);
  check(!mirror || (existingTag && mirror.tag_name === tag && mirror.id), 'Unexpected Gitee release');
  // Gitee's release API omits attachment digests. Mirror the verified GitHub digest
  // so a Gitee-only client can validate the mod without contacting GitHub.
  const metadata = {
    tag_name: tag, name: release.name || tag,
    body: (release.body || release.html_url).trimEnd() + '\n\nSHA-256: ' + asset.digest.slice('sha256:'.length),
    prerelease: release.prerelease
  };
  if (!existingTag) {
    push(ref + ':' + ref);
    if (!dryRun) check(remoteRef(ref) === sha, 'Tag push verification failed');
  }
  if (!mirror && !dryRun) {
    mirror = await gitee('', 'POST', { ...metadata, target_commitish: sha });
    check(mirror?.id && mirror.tag_name === tag, 'Gitee did not create the release');
  }

  if (!release.prerelease && process.env.SYNC_README !== 'true') syncReleaseBranch(sha);
  const filesPath = '/' + mirror?.id + '/attach_files';
  const findFile = async () => {
    const files = await gitee(filesPath + '?per_page=100');
    check(Array.isArray(files) && files.length < 100, 'Unexpected attachment list');
    return files.find(file => file.name === asset.name);
  };
  let file = mirror && await findFile();
  if (!file && !dryRun) {
    console.log('Uploading to Gitee:', asset.name, asset.size, 'bytes');
    try {
      uploadZip(filesPath, asset.name, zip);
    } catch (error) {
      // The server can finish an upload even when its response times out.
      // Recheck by name before considering a retry. Never replace another ZIP.
      if (!(await findFile())) throw error;
    }
    file = await findFile();
    check(file, 'Uploaded attachment not listed by Gitee');
  }
  if (file) {
    check(file.id && Number(file.size) === asset.size, 'Different file already exists. Nothing overwritten.');
    for (let attempt = 0; ; attempt++) {
      try {
        await verifiedZip(api + filesPath + '/' + file.id + '/download', asset);
        break;
      } catch (error) {
        if (attempt === 2) throw error;
        await wait(3000);
      }
    }
    console.log('Gitee ZIP verified:', asset.digest);
    // Gitee's web editor uses CRLF. Don't rewrite a release for line endings alone.
    const normalize = body => (body || '').replace(/\r\n/g, '\n').trimEnd();
    const changed = mirror.name !== metadata.name || mirror.prerelease !== metadata.prerelease ||
      normalize(mirror.body) !== normalize(metadata.body);
    if (!dryRun && changed) {
      await gitee('/' + mirror.id, 'PATCH', metadata);
    }
  }
  if (process.env.SYNC_README === 'true') syncReadme();
  console.log(dryRun ? 'Dry run complete. No changes made.' : 'Published: https://gitee.com/' + target + '/releases');
}

main().catch(error => {
  console.error(error.message);
  process.exitCode = 1;
});
