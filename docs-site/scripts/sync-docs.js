// Puts the site together in `content/`: what is written for the site alone (`site/`), and the
// repository's own documents, which stay where they are and are published from there.

import { cp, mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const siteDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const root = path.resolve(siteDir, '..');
const content = path.join(siteDir, 'content');

const REPOSITORY = 'https://github.com/iyulab/code-beaker';

// Repository document → where the site publishes it. Those addresses are public: keep them.
const DOCUMENTS = {
  'README.md': {
    target: 'docs/intro.md',
    title: 'Introduction',
    description: 'What CodeBeaker runs, how to install it and how to start it.',
  },
  'docs/USAGE.md': {
    target: 'docs/usage.md',
    title: 'Usage guide',
    description: 'Sessions, commands and settings of CodeBeaker, with examples.',
  },
  'docs/ARCHITECTURE.md': {
    target: 'docs/architecture.md',
    title: 'Architecture',
    description: 'The session and runtime core of CodeBeaker.',
  },
  'docs/API.md': {
    target: 'docs/api/overview.md',
    title: 'API reference',
    description: 'Every HTTP path the CodeBeaker server answers.',
  },
};

/**
 * A relative link to a published document stays inside the site; any other goes to the repository.
 * There is no list of what to rewrite, so nothing can be missing from it. Absolute addresses and
 * anchors are left alone, and so is everything inside code.
 */
function rewriteLinks(markdown, source) {
  const from = path.posix.dirname(DOCUMENTS[source].target);

  return markdown.replace(
    /(```[\s\S]*?```|`[^`\n]+`)|(!?)\[([^\]]*)\]\(([^)\s]+)\)/g,
    (match, code, bang, text, target) => {
      if (code !== undefined || /^(?:[a-z][a-z0-9+.-]*:|\/|#)/i.test(target)) {
        return match;
      }

      const [file, anchor] = target.split(/(?=#)/);
      const inRepository = path.posix
        .join(path.posix.dirname(source), file)
        .replace(/\/$/, '');
      const published = DOCUMENTS[inRepository];
      const address = published && !bang
        ? path.posix.relative(from, published.target)
        : `${REPOSITORY}/${bang ? 'raw' : file.endsWith('/') ? 'tree' : 'blob'}/main/${inRepository}`;

      return `${bang}[${text}](${address}${anchor ?? ''})`;
    });
}

await rm(content, { recursive: true, force: true });
await cp(path.join(siteDir, 'site'), content, { recursive: true });

for (const [source, { target, title, description }] of Object.entries(DOCUMENTS)) {
  const markdown = await readFile(path.join(root, source), 'utf8');
  const destination = path.join(content, target);
  await mkdir(path.dirname(destination), { recursive: true });
  await writeFile(
    destination,
    `---\ntitle: ${title}\ndescription: ${description}\n---\n${rewriteLinks(markdown, source)}`);
}
