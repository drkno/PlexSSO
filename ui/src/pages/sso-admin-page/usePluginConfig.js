import { useCallback, useEffect, useState } from 'react';
import { adminApi } from '../../common/api';

/** Loads one plugin's config for editing, with its own save, separate from the main config. */
const usePluginConfig = name => {
    const [saved, setSaved] = useState(null);
    const [config, setConfig] = useState(null);
    const [status, setStatus] = useState({ state: 'loading' });

    const load = useCallback(async () => {
        const result = await adminApi.getPluginConfig(name);
        if (result.ok) {
            setSaved(result.data);
            setConfig(result.data);
            setStatus({ state: 'ready' });
        } else {
            setStatus({ state: 'missing' });
        }
    }, [name]);

    useEffect(() => { load(); }, [load]);

    const save = async () => {
        setStatus({ state: 'saving' });
        const result = await adminApi.savePluginConfig(name, config);
        if (!result.ok) {
            setStatus({ state: 'ready', error: result.data?.error || 'Saving failed.' });
            return;
        }
        // Reload so secrets come back masked and the form matches what was stored
        await load();
        setStatus({ state: 'ready', savedAt: Date.now() });
    };

    return {
        config,
        status,
        dirty: JSON.stringify(config) !== JSON.stringify(saved),
        update: changes => setConfig(current => ({ ...current, ...changes })),
        replace: setConfig,
        discard: () => setConfig(saved),
        save
    };
};

export default usePluginConfig;
