const releaseRepo = 'https://github.com/CoreSecFrame/PyClicker/releases';
const releasesApi = 'https://api.github.com/repos/CoreSecFrame/PyClicker/releases?per_page=30';

function releaseAsset(release, name) {
  return release.assets.find(asset => asset.name === name && asset.state === 'uploaded' && asset.size > 0);
}

async function updateDownloads() {
  let releases;
  try {
    const response = await fetch(releasesApi);
    if (!response.ok) return;
    releases = await response.json();
  } catch {
    return;
  }
  if (!Array.isArray(releases)) return;

  const stableReleases = releases
    .filter(release => !release.draft && !release.prerelease && release.published_at && Array.isArray(release.assets))
    .sort((left, right) => Date.parse(right.published_at) - Date.parse(left.published_at));

  for (const row of document.querySelectorAll('[data-asset]')) {
    const name = row.dataset.asset;
    const download = row.querySelector('[data-download]');
    const release = stableReleases.find(candidate => releaseAsset(candidate, name));
    if (!release) {
      if (download.hidden) {
        const status = row.querySelector('[data-status]');
        status.textContent = 'No stable package published yet.';
        status.hidden = false;
      }
      continue;
    }

    const tag = encodeURIComponent(release.tag_name);
    download.href = `${releaseRepo}/download/${tag}/${name}`;
    download.setAttribute('aria-label', `Download PyClicker for ${row.querySelector('strong').textContent}`);
    download.hidden = false;

    const notes = row.querySelector('[data-release]');
    notes.href = `${releaseRepo}/tag/${tag}`;
    notes.textContent = release.tag_name;

    if (releaseAsset(release, 'SHA256SUMS.txt')) {
      const checksums = row.querySelector('[data-checksums]');
      checksums.href = `${releaseRepo}/download/${tag}/SHA256SUMS.txt`;
      checksums.hidden = false;
    }
  }
}

for (const link of document.querySelectorAll('[data-overlay]')) {
  link.addEventListener('click', event => {
    event.preventDefault();
    document.getElementById(link.dataset.overlay)?.classList.add('show');
  });
}

for (const overlay of document.querySelectorAll('.overlay')) {
  overlay.addEventListener('click', event => {
    if (event.target === overlay) overlay.classList.remove('show');
  });
  overlay.querySelector('.close-btn')?.addEventListener('click', event => {
    event.preventDefault();
    overlay.classList.remove('show');
  });
}

updateDownloads();
