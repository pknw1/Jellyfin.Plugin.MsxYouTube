#!/bin/bash
#
if [[ $# -eq 0 ]];
then
    echo "build requires a version number"
    echo "${0} <version>"
    exit 1
fi


PRODUCT="MSXYoutube"
VERSION="1.0.1.${1}"
FILENAME="Jellyfin.Plugin.MsxYouTube.dll"
FOLDER="${PRODUCT}_${VERSION}"

FOLDER_EXISTS=$(if [[ -d ${FOLDER} ]]; then rm -rf ${FOLDER} && echo "        [X] Removed folder ${FOLDER}"; fi)
FOLDER_CREATE=$(mkdir -p $FOLDER && echo "        [X] Created folder ${FOLDER}")

cat << EOF

    Building $PRODUCT
    -----------------

    VERSION: $VERSION
    FOLDER: $FOLDER

EOF

FOLDER_EXISTS=$(if [[ -d ${FOLDER} ]]; then rm -rf ${FOLDER} && echo "        [X] Removed folder ${FOLDER}"; fi)
echo "  ${FOLDER_EXISTS}" && sleep 1

FOLDER_CREATE=$(mkdir -p $FOLDER && echo "        [X] Created folder ${FOLDER}")
echo "  ${FOLDER_CREATE}" && sleep 1

cat <<EOF > "meta.${VERSION}"
{
  "category": "General",
  "guid": "b7e4c1a2-5d3f-4e8a-9c6b-2f1a7d8e9b30",
  "name": "MSX YouTube",
  "description": "Browse and play YouTube (search, channels, saved playlists) from Media Station X.",
  "overview": "Serves YouTube search, channel libraries and saved playlists to Media Station X as Formatted JSON.",
  "owner": "",
  "targetAbi": "10.11.0.0",
  "timestamp": "2026-12-12T00:00:00Z",
  "version": "$VERSION",
  "status": "Active",
  "autoUpdate": false
}
EOF

META_EXISTS=$(if [[ -f meta.$VERSION ]]; then echo "[X] updated meta.json"; else echo "[ ] failed on meta.json" && exit; fi)
echo "  ${META_EXISTS}" && sleep 1

META_COPY=$(mv meta.$VERSION ${FOLDER}/meta.json && echo "[X] updated plugin folder")
echo "  ${META_COPY}" && sleep 1

echo "  [X] Starting Build" && sleep 1
BUILDER=$(dotnet publish -c Release -o v$VERSION 2>&1) 
echo "  [X] Build Complete" && sleep 1

FINISH=$(cp v${VERSION}/${FILENAME} ${FOLDER}/${FILENAME} && echo "[X] Plugin Build Complete")
echo "	${FINISH}" && sleep 1

chmod -R 777 *
ls -lrth | grep "${VERSION}"
realpath ${FOLDER}
