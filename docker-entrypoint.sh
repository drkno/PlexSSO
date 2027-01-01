#!/bin/sh
# Runs PlexSSO without root privileges, even when the container is started as root (the default). Starting as root is
# only needed to take over a /config volume that an older version, which did run as root, wrote to.
set -e

if [ "$(id -u)" = 0 ]; then
    uid="${PUID:-1654}"
    gid="${PGID:-1654}"
    # Only PlexSSO's own files: others may be mounted here too, such as Plex's Preferences.xml, which Plex must still be
    # able to read. Only those that need it, so volumes that don't support changing owners work if they are already right.
    # -h: never follow links, as those could point at files outside the volume
    find /config -maxdepth 1 \( -path /config -o -name config.json -o -name '*.config.json' -o -name 'key-*.xml' \
        -o -name '*.sessions*' \) \( ! -user "$uid" -o ! -group "$gid" \) -exec chown -h "$uid:$gid" {} + ||
        echo "WARNING: could not change the owner of everything PlexSSO keeps in /config to $uid:$gid" >&2
    # Enforce owner-only permissions on PlexSSO's own secret/key/session files (even on bind-mounted host volumes)
    find /config -maxdepth 1 -type f \( -name config.json -o -name '*.config.json' -o -name 'key-*.xml' \
        -o -name '*.sessions*' \) -exec chmod 600 {} + 2>/dev/null || true
    exec setpriv --reuid "$uid" --regid "$gid" --clear-groups --no-new-privs \
        dotnet /app/PlexSSO.dll --config /config/ "$@"
fi

exec dotnet /app/PlexSSO.dll --config /config/ "$@"
