# CodeBeaker documentation site

The source of <https://iyulab.github.io/code-beaker/>, built with
[canopy-page](https://github.com/iyulab/canopy-page).

- `site/` — the settings, the home page and the logo: what exists for the site alone.
- `scripts/sync-docs.js` — puts `site/` and the repository's own documents (`README.md` and those
  in `docs/`) together in `content/`. It lists which document is published at which address.
- `content/` and `build/` are generated and not committed.

```bash
npm ci
npm run check   # report broken links and settings without building
npm run build   # write the site to build/
npm start       # serve it locally and rebuild on change
```

`.github/workflows/docs-deploy.yml` builds the site on every pull request that touches it and
publishes it from `main`. `docs/archive/` records past development phases and is not published.
