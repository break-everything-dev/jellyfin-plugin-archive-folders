// Bundles the parts of Jellyfin's web client that the settings page uses: the emby-* form
// elements, the dashboard's dialogs and the theme colours. The rest of the client (router, player,
// server connection) is replaced by empty stand-ins.
//   npm install esbuild sass @mui/material@7 @emotion/react @emotion/styled react react-dom webcomponents.js@0.7.24 \
//     dompurify@2.5.9 escape-html lodash-es material-design-icons-iconfont@6.7.0 @jellyfin/ux-web
//   node web_client.mjs <jellyfin-web 12.4 checkout> <out dir>     (copy this file beside node_modules first)
import * as esbuild from 'esbuild';
import * as sass from 'sass';
import fs from 'node:fs';
import path from 'node:path';

const [web, out] = process.argv.slice(2).map(p => path.resolve(p));
const src = path.join(web, 'src');
fs.mkdirSync(out, { recursive: true });

const STUBS = {
    'components/router/appRouter': 'export const appRouter = { ready: () => Promise.resolve() };',
    'lib/globalize': 'const words = { ButtonOk: "OK", ButtonCancel: "Cancel", ButtonGotIt: "Got it" }; const g = { translate: k => words[k] || k, translateHtml: h => h.replace(/\\$\\{(\\w+)\\}/g, (m, k) => words[k] || k), getIsRTL: () => false, getIsElementRTL: () => false }; export default g; export const getIsRTL = g.getIsRTL; export const translate = g.translate;',
    'scripts/inputManager': 'export default { on() {}, off() {}, notify() {} };',
    'components/loading/loading': 'export function hide() {} export function show() {} export default { hide, show };',
    'components/apphost': 'export const appHost = { supports: () => false, getDefaultLayout: () => "desktop" }; export const safeAppHost = appHost;',
    RootAppRouter: 'export const history = { push() {}, back() {}, listen: () => () => {}, location: { pathname: "", search: "", state: {} } };'
};
const bare = p => p.replace(/\.(ts|tsx|js)$/, '');
const roots = fs.readdirSync(src);
const webClient = {
    name: 'jellyfin-web',
    setup(build) {
        build.onResolve({ filter: /.*/ }, args => {
            if (args.kind === 'entry-point' || args.namespace === 'stub') {
                return undefined;
            }
            const local = args.path.startsWith('.') ? path.relative(src, path.resolve(args.resolveDir, args.path)) : args.path;
            if (STUBS[bare(local)]) {
                return { path: bare(local), namespace: 'stub' };
            }
            if (!args.path.startsWith('.') && roots.includes(args.path.split('/')[0].replace(/\.\w+$/, ''))) {
                return build.resolve('./' + args.path, { resolveDir: src, kind: args.kind });
            }
            return undefined;
        });
        build.onLoad({ filter: /.*/, namespace: 'stub' }, args => ({ contents: STUBS[args.path], loader: 'js' }));
        build.onLoad({ filter: /\.scss$/ }, args => ({ contents: css(args.path), loader: 'css', resolveDir: path.dirname(args.path) }));
        build.onLoad({ filter: /\.html$/ }, args => ({ contents: fs.readFileSync(args.path, 'utf8'), loader: 'text' }));
    }
};
function css(file) {
    return sass.compile(file, { loadPaths: [src, path.resolve('node_modules')], logger: sass.Logger.silent }).css.replace(/url\([^)]*(ux-web|\.woff|\.png|\.svg|\.eot|\.ttf)[^)]*\)/g, 'url(data:,)');
}
const common = { bundle: true, plugins: [webClient], nodePaths: [path.resolve('node_modules')], loader: { '.woff': 'dataurl', '.woff2': 'dataurl', '.ttf': 'dataurl', '.eot': 'empty', '.svg': 'dataurl', '.png': 'dataurl' }, logLevel: 'error', define: { 'process.env.NODE_ENV': '"production"', __WEBPACK_SERVE__: 'false', __COMMIT_SHA__: '""', __JF_BUILD_VERSION__: '""', __PACKAGE_JSON_VERSION__: '""', __PACKAGE_JSON_NAME__: '""', __USE_SYSTEM_FONTS__: 'true' } };

await esbuild.build({
    ...common,
    stdin: {
        resolveDir: src,
        contents: `
            import 'webcomponents.js/webcomponents-lite';
            import './styles/site.scss';
            import './styles/dashboard.scss';
            import './styles/flexstyles.scss';
            import './elements/emby-button/emby-button';
            import './elements/emby-checkbox/emby-checkbox';
            import './elements/emby-input/emby-input';
            import './elements/emby-select/emby-select';
            import alert from './components/alert';
            import confirm from './components/confirm/confirm';
            // As in utils/dashboard.js.
            window.Dashboard = {
                alert: o => alert({ title: o.title, text: o.message }),
                confirm: (message, title, callback) => confirm(message, title).then(() => callback(true)).catch(() => callback(false)),
                showLoadingMsg() {}, hideLoadingMsg() {}, processPluginConfigurationUpdateResult() {}
            };`
    },
    outfile: path.join(out, 'client.js')
});
await esbuild.build({
    ...common,
    stdin: { resolveDir: src, contents: `import theme from './themes'; export const sheets = theme.generateStyleSheets ? theme.generateStyleSheets() : [];`, loader: 'ts' },
    format: 'esm', platform: 'node', outfile: path.join(out, 'themes.mjs')
});
const { sheets } = await import(path.join(out, 'themes.mjs'));
const text = sheet => Object.entries(sheet).map(([sel, rules]) => `${sel} { ${Object.entries(rules).filter(([, v]) => typeof v !== 'object').map(([k, v]) => `${k}: ${v};`).join(' ')} }`).join('\n');
fs.writeFileSync(path.join(out, 'palette.css'), sheets.map(text).join('\n'));
for (const name of fs.readdirSync(path.join(src, 'themes')).filter(n => fs.existsSync(path.join(src, 'themes', n, 'theme.scss')))) {
    const folder = path.join(src, 'themes', name);
    fs.writeFileSync(path.join(out, `theme-${name}.css`), css(path.join(folder, 'theme.scss')));
    fs.readdirSync(folder).filter(f => /\.(jpg|png|webp)$/.test(f)).forEach(f => fs.copyFileSync(path.join(folder, f), path.join(out, f)));
}
console.log(fs.readdirSync(out).join(' '));
