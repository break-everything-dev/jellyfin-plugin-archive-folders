#!/bin/bash
export PATH=/opt/node24/package/bin:$PATH NODE_OPTIONS=--max-old-space-size=2048 NODE_ENV=production
cd /tmp/src/jellyfin-web
taskset -c 0-2 npx webpack --config webpack.prod.js --stats errors-warnings > /tmp/web-build.log 2>&1; rc=$?; echo "EXIT $rc" >> /tmp/web-build.log
[ $rc = 0 ] && sudo rm -rf /opt/jellyfin-web-12.4 && sudo cp -r dist /opt/jellyfin-web-12.4 && echo "INSTALLED" >> /tmp/web-build.log
