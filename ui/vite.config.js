import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

const rootDir = path.dirname(fileURLToPath(import.meta.url));

// In development the API runs separately (dotnet run), on PlexSSO's usual port
const backend = 'http://localhost:4200';

export default defineConfig(() => {
    return {
        resolve: {
            alias: [
                { find: '@plexsso', replacement: path.resolve(rootDir, 'src') },
                // Plugin UI modules live under ../backend/Plugins/*/ui, outside ui/node_modules
                { find: /^react(\/.*)?$/, replacement: path.resolve(rootDir, 'node_modules/react') + '$1' },
                { find: /^react-dom(\/.*)?$/, replacement: path.resolve(rootDir, 'node_modules/react-dom') + '$1' },
            ],
        },
        build: {
            outDir: 'build',
        },
        server: {
            fs: {
                // Only allow the UI itself and plugin UI folders (never backend/build or config files)
                allow: [rootDir, path.resolve(rootDir, '../backend/Plugins')],
                deny: ['.env', '.env.*', '*.{crt,pem}', '*.config.json', '*.sessions*', 'key-*.xml'],
            },
            proxy: {
                '/api': backend,
                '/redirect': backend,
                '/oidc': backend,
                '/.well-known': backend,
            },
        },
        plugins: [react()],
    };
});
