#!/bin/bash
#
if [[ $# -eq 0 ]];
then
    echo "build requires a version number"
    echo "${0} <version>"
    exit 1
fi


PRODUCT="MSXYoutube"
VERSION="1.0.0.${1}"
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
META_COPY=$(mv meta.$VERSION ${FOLDER}/meta.json && echo "[X] updated plugin folder")

BUILDER=$(dotnet publish -c Release -o v$VERSION 2>&1) 
FINISH=$(cp v${VERSION}/${FILENAME} ${FOLDER}/${FILENAME} && echo "[X] Plugin Build Complete")

echo "	${FOLDER_EXISTS}" && sleep 3
echo "	${FOLDER_CREATE}" && sleep 3
echo "	${META_EXISTS}" && sleep 3
echo "	${META_COPY}" && sleep 3
echo "	[X] Starting Build" && sleep 3
echo "	${BUILDER}" && sleep 3
echo "	${FINISH}" && sleep 3
echo " "

ls -lrth 
