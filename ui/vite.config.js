import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// In development the API runs separately (dotnet run), on PlexSSO's usual port
const backend = 'http://localhost:4200';

export default defineConfig(() => {
    return {
        build: {
            outDir: 'build',
        },
        server: {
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
