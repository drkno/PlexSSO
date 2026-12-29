// Build-time discovery of plugin UI manifests living alongside each plugin in backend/Plugins/*/ui/
const modules = import.meta.glob('../../../backend/Plugins/*/ui/index.{js,jsx}', { eager: true });

export const pluginUis = Object.values(modules)
    .map(mod => mod.default)
    .filter(Boolean);

export const getPluginUi = name => pluginUis.find(plugin => plugin.name === name) || null;

export const pluginAdminSections = pluginUis
    .filter(plugin => plugin.adminSection)
    .map(plugin => ({ ...plugin.adminSection, pluginName: plugin.name }));

export const hasCustomAdminSection = name => pluginUis.some(plugin => plugin.name === name && !!plugin.adminSection);

export const findPluginRoute = path => {
    for (const plugin of pluginUis) {
        for (const route of plugin.routes || []) {
            if (path.startsWith(route.path)) {
                return { pluginName: plugin.name, clearHash: !!route.clearHash, Component: route.Component };
            }
        }
    }
    return null;
};
