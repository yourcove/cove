import { buildReleaseDocs } from '../scripts/releases.mjs';
import { fileURLToPath } from 'node:url';
import { defineConfig } from 'astro/config';
import mdx from '@astrojs/mdx';
import sitemap from '@astrojs/sitemap';
import starlight from '@astrojs/starlight';
import { isProductionDeployment, PREVIEW_ROBOTS, PRODUCTION_ROBOTS, resolveSiteUrl } from './src/lib/deployment.ts';
import { COVE_REPO, COVE_SITE } from './src/lib/site.ts';
import { DEFAULT_OG_IMAGE, SITE_DESCRIPTION, SITE_NAME, getAbsoluteUrl, getDocsSiteSchema } from './src/lib/seo.ts';

const [, repo] = (process.env.GITHUB_REPOSITORY ?? '').split('/');
const configuredSite = resolveSiteUrl(process.env.SITE_URL ?? COVE_SITE);
const isProduction = isProductionDeployment();
const site = isProduction ? configuredSite : undefined;
const isGitHubPages = configuredSite.includes('github.io');
const base = isGitHubPages && repo ? `/${repo}/` : '/';
const docsOgImage = getAbsoluteUrl(DEFAULT_OG_IMAGE, site);
const sitemapUrl = new URL('sitemap-index.xml', `${configuredSite.replace(/\/+$/, '')}/`).href;
// Starlight otherwise adds its sitemap integration automatically, even when a preview
// intentionally has no public site URL. This named no-op keeps previews warning-free.
const previewSitemap = { name: '@astrojs/sitemap', hooks: {} };

export default defineConfig({
  site,
  base,
  // Shared guide screenshots live outside the Astro project root.
  vite: {
    server: {
      fs: {
        allow: [
          fileURLToPath(new URL('.', import.meta.url)),
          fileURLToPath(new URL('../docs/feature-guides/assets/', import.meta.url)),
        ],
      },
    },
  },
  redirects: {
    '/docs/user/walkthroughs/mark-moments-and-build-compilations/': '/docs/user/walkthroughs/mark-and-discover-moments-with-segments/',
    '/docs/get-started/': '/docs/user/walkthroughs/first-library/',
    '/docs/tutorial/': '/docs/user/walkthroughs/first-library/',
    '/docs/user/getting-started/first-run-setup/': '/docs/user/walkthroughs/first-library/',
    '/docs/user/getting-started/first-scan/': '/docs/user/walkthroughs/first-library/',
    '/docs/user/getting-started/import-existing-library/': '/docs/user/walkthroughs/move-from-stash/',
    '/docs/user/walkthroughs/identify-your-library/': '/docs/user/walkthroughs/match-your-library/',
    '/docs/tutorial/explore-your-library/': '/docs/user/library/browse/',
    '/docs/tutorial/find-anything/': '/docs/user/library/search-and-filters/',
    '/docs/tutorial/organize-a-collection/': '/docs/user/library/organizing/',
  },
  integrations: [
    starlight({
      title: SITE_NAME,
      description: SITE_DESCRIPTION,
      titleDelimiter: '\u00B7',
      favicon: '/favicon.svg',
      components: {
        Banner: './src/components/starlight/Banner.astro',
        Head: './src/components/starlight/Head.astro',
        Sidebar: './src/components/starlight/Sidebar.astro',
        SiteTitle: './src/components/starlight/SiteTitle.astro',
      },
      customCss: ['./src/styles/global.css'],
      social: [
        {
          icon: 'github',
          label: 'GitHub',
          href: COVE_REPO,
        },
      ],
      head: [
        {
          tag: 'meta',
          attrs: {
            name: 'robots',
            content: isProduction ? PRODUCTION_ROBOTS : PREVIEW_ROBOTS,
          },
        },
        ...(isProduction
          ? [{
              tag: 'link',
              attrs: {
                rel: 'sitemap',
                href: sitemapUrl,
              },
            }]
          : []),
        {
          tag: 'meta',
          attrs: {
            property: 'og:image',
            content: docsOgImage,
          },
        },
        {
          tag: 'meta',
          attrs: {
            name: 'twitter:image',
            content: docsOgImage,
          },
        },
        {
          tag: 'meta',
          attrs: {
            name: 'application-name',
            content: SITE_NAME,
          },
        },
        {
          tag: 'script',
          attrs: {
            type: 'application/ld+json',
          },
          content: JSON.stringify(getDocsSiteSchema()),
        },
      ],
      sidebar: [
        {
          label: 'Walkthroughs',
          items: [
            {
              label: 'Install Cove',
              collapsed: true,
              items: [
                { link: '/docs/user/getting-started/install/', label: 'Choose an installation' },
                { link: '/docs/user/getting-started/install-windows/', label: 'Windows' },
                { link: '/docs/user/getting-started/install-macos/', label: 'macOS' },
                { link: '/docs/user/getting-started/install-linux/', label: 'Linux' },
                { link: '/docs/user/getting-started/install-docker/', label: 'Docker' },
              ],
            },
            { link: '/docs/user/walkthroughs/first-library/', label: 'Set up your first library' },
            { link: '/docs/user/walkthroughs/move-from-stash/', label: 'Move from Stash' },
            { link: '/docs/user/walkthroughs/match-your-library/', label: 'Match your library' },
            { link: '/docs/user/walkthroughs/add-new-content/', label: 'Add new content' },
            { link: '/docs/user/walkthroughs/clean-up-a-library/', label: 'Clean up a library' },
            { link: '/docs/user/walkthroughs/mark-and-discover-moments-with-segments/', label: 'Mark and discover moments with segments' },
            { link: '/docs/user/walkthroughs/build-and-play-compilations/', label: 'Build and play compilations' },
            { link: '/docs/user/walkthroughs/share-with-other-people/', label: 'Share with other people' },
          ],
        },
        {
          label: 'User Guide',
          items: [
            { link: '/docs/user/', label: 'User Guide' },
            {
              label: 'Media types',
              items: [
                { link: '/docs/user/library/media-types/', label: 'Media types' },
                { link: '/docs/user/library/media-types/videos/', label: 'Videos' },
                { link: '/docs/user/library/media-types/images/', label: 'Images' },
                { link: '/docs/user/library/media-types/galleries/', label: 'Galleries' },
                { link: '/docs/user/library/media-types/audio/', label: 'Audio' },
                { link: '/docs/user/library/media-types/text/', label: 'Text' },
              ],
            },
            {
              label: 'Browse and play',
              items: [
                { link: '/docs/user/library/browse/', label: 'Browse your library' },
                { link: '/docs/user/library/list-pages/', label: 'Use list pages' },
                { link: '/docs/user/library/detail-pages/', label: 'Use detail pages' },
                { link: '/docs/user/library/playback/', label: 'Use playback and the timeline' },
                { link: '/docs/user/library/virtual-reality/', label: 'Watch videos in VR' },
                { link: '/docs/user/library/performers/', label: 'Browse performers' },
                { link: '/docs/user/library/studios/', label: 'Browse studios' },
                { link: '/docs/user/library/special-views/', label: 'Use feed, vertical, and graph views' },
              ],
            },
            {
              label: 'Find things',
              items: [
                { link: '/docs/user/library/search-and-filters/', label: 'Search and filters' },
                { link: '/docs/user/library/search-and-filters/saved/', label: 'Use saved filters' },
                { link: '/docs/user/library/search-and-filters/recipes/', label: 'Search recipes' },
                { link: '/docs/user/library/search-and-filters/combine/', label: 'Combine filters' },
                {
                  link: '/docs/user/library/search-and-filters/related-performers/',
                  label: 'Filter by related performers',
                },
              ],
            },
            {
              label: 'Organize your library',
              items: [
                { link: '/docs/user/library/organizing/', label: 'Organizing your library' },
                { link: '/docs/user/library/dynamic-groups/', label: 'When to use dynamic groups' },
                { link: '/docs/user/library/segments-and-compilations/', label: 'Segments and compilations' },
                { link: '/docs/user/library/custom-fields/', label: 'Custom fields' },
                { link: '/docs/user/library/custom-fields/json/', label: 'JSON custom fields' },
              ],
            },
            {
              label: 'Keyboard shortcuts',
              items: [
                { link: '/docs/user/interface/keyboard-shortcuts/', label: 'Keyboard shortcuts' },
                { link: '/docs/user/interface/keyboard-shortcuts/customize/', label: 'Customize keyboard shortcuts' },
              ],
            },
            {
              label: 'Customize Cove',
              items: [
                { link: '/docs/user/interface/themes-and-layout/', label: 'Customize themes and layout' },
                { link: '/docs/user/extensions/', label: 'Discover and install extensions' },
              ],
            },
            {
              label: 'Metadata',
              items: [
                { link: '/docs/user/metadata/provenance/', label: 'Metadata provenance' },
                { link: '/docs/user/metadata/providers-scrapers-downloaders/', label: 'Providers, scrapers, and downloaders' },
              ],
            },
            {
              label: 'Users and sharing',
              items: [
                { link: '/docs/user/security/users-roles-permissions/', label: 'Users, roles, and permissions' },
              ],
            },
            {
              label: 'Operations and backups',
              items: [
                { link: '/docs/user/admin/backups-migrations-upgrades/', label: 'Backups, migrations, and upgrades' },
                { link: '/docs/user/admin/opentelemetry/', label: 'OpenTelemetry export' },
              ],
            },
            { link: '/docs/user/troubleshooting/', label: 'Troubleshooting' },
          ],
        },
        { label: 'Release notes', collapsed: true, items: buildReleaseDocs(!isProduction) },
        {
          label: 'Developer',
          items: [
            { link: '/docs/developer/', label: 'Developer overview' },
            { link: '/docs/developer/design-guidelines/', label: 'Design principles and guidelines' },
            {
              label: 'Develop Cove locally',
              items: [
                { link: '/docs/developer/getting-started/local-development/', label: 'Run Cove locally' },
                { link: '/docs/developer/contributing/core-development/', label: 'Core contribution policy' },
                { link: '/docs/developer/contributing/scan-stress-testing/', label: 'Test filesystem scanning' },
              ],
            },
            {
              label: 'Extension tutorials',
              items: [
                { link: '/docs/developer/extensions/create-extension/', label: 'Create an extension' },
                { link: '/docs/developer/extensions/create-scraper/', label: 'Create a scraper' },
                { link: '/docs/developer/extensions/create-downloader/', label: 'Create a downloader' },
              ],
            },
            {
              label: 'Architecture and packaging',
              items: [
                { link: '/docs/developer/extensions/overview/', label: 'Extension architecture' },
                { link: '/docs/developer/architecture/logging/', label: 'Logging policy' },
                { link: '/docs/developer/extensions/packaging/', label: 'Package an extension' },
                { link: '/docs/developer/extensions/permissions/', label: 'Extension permissions' },
                { link: '/docs/developer/extensions/extension-points/', label: 'Extension point catalog' },
                { link: '/docs/developer/extensions/events/', label: 'Extension events' },
                { link: '/docs/developer/extensions/ui-extension-points/', label: 'UI extension points' },
                { link: '/docs/developer/extensions/frontend-runtime/', label: 'Frontend runtime API' },
              ],
            },
            {
              label: 'API',
              items: [
                { link: '/docs/developer/api/overview/', label: 'API surface' },
              ],
            },
            {
              label: 'Documentation',
              items: [
                { link: '/docs/guides/', label: 'Documentation map' },
                { link: '/docs/developer/contributing/website/', label: 'Documentation style guide' },
              ],
            },
          ],
        },
        {
          label: 'Reference',
          items: [
            { link: '/docs/reference/', label: 'Reference overview' },
            { link: '/docs/terminology/', label: 'Terminology' },
            {
              label: 'Library and media',
              items: [
                { link: '/docs/reference/library/', label: 'Library' },
                { link: '/docs/reference/library-paths/', label: 'Library paths' },
                { link: '/docs/reference/media/', label: 'Media' },
                { link: '/docs/reference/videos/', label: 'Videos reference' },
                { link: '/docs/reference/video-text-search/', label: 'Video text search' },
                { link: '/docs/reference/images/', label: 'Images reference' },
                { link: '/docs/reference/galleries/', label: 'Galleries reference' },
                { link: '/docs/reference/audio/', label: 'Audio reference' },
                { link: '/docs/reference/text/', label: 'Text reference' },
                { link: '/docs/reference/generated-media/', label: 'Generated media' },
              ],
            },
            {
              label: 'Organization',
              items: [
                { link: '/docs/reference/tags/', label: 'Tags' },
                { link: '/docs/reference/performers/', label: 'Performers' },
                { link: '/docs/reference/studios/', label: 'Studios' },
                { link: '/docs/reference/groups/', label: 'Groups' },
                { link: '/docs/reference/raw-segments/', label: 'Raw segments' },
                { link: '/docs/reference/segments/', label: 'Segments' },
                { link: '/docs/reference/sub-videos/', label: 'Sub-videos' },
                { link: '/docs/reference/compilations/', label: 'Compilations' },
                { link: '/docs/reference/dynamic-groups/', label: 'Dynamic groups' },
                { link: '/docs/reference/saved-filters/', label: 'Saved filters' },
              ],
            },
            {
              label: 'Intake and metadata',
              items: [
                { link: '/docs/reference/scans/', label: 'Scans' },
                { link: '/docs/reference/intake/', label: 'Intake' },
                { link: '/docs/reference/metadata/', label: 'Metadata' },
                { link: '/docs/reference/metadata-providers/', label: 'Metadata providers' },
                { link: '/docs/reference/scrapers/', label: 'Scrapers' },
                { link: '/docs/reference/downloaders/', label: 'Downloaders' },
                { link: '/docs/reference/metadata-servers/', label: 'Metadata servers' },
                { link: '/docs/reference/provenance/', label: 'Provenance' },
              ],
            },
            {
              label: 'Extensions',
              items: [
                { link: '/docs/reference/extensions/', label: 'Extensions' },
                { link: '/docs/reference/extension-points/', label: 'Extension points' },
                { link: '/docs/reference/extension-events/', label: 'Extension event envelope' },
                { link: '/docs/reference/entity-lifecycle-event-payloads/', label: 'Lifecycle event payloads' },
                { link: '/docs/reference/rating-event-payloads/', label: 'Rating event payloads' },
                { link: '/docs/reference/contributions/', label: 'Contributions' },
                { link: '/docs/reference/manifests/', label: 'Manifests' },
                { link: '/docs/reference/ui-extensions/', label: 'UI extensions' },
                { link: '/docs/reference/manifest-only-extensions/', label: 'Manifest-only extensions' },
              ],
            },
            {
              label: 'Access and operation',
              items: [
                { link: '/docs/reference/instances/', label: 'Instances' },
                { link: '/docs/reference/users/', label: 'Users' },
                { link: '/docs/reference/owners/', label: 'Owner' },
                { link: '/docs/reference/roles/', label: 'Roles' },
                { link: '/docs/reference/role-assignments/', label: 'Role assignments' },
                { link: '/docs/reference/permissions/', label: 'Permissions' },
                { link: '/docs/reference/content-rules/', label: 'Content rules' },
                { link: '/docs/reference/personal-state/', label: 'Personal state' },
                { link: '/docs/reference/api-tokens/', label: 'API tokens' },
                { link: '/docs/reference/share-links/', label: 'Share links' },
              ],
            },
          ],
        },
      ],
      lastUpdated: true,
      credits: false,
    }),
    mdx(),
    isProduction ? sitemap() : previewSitemap,
  ],
});
