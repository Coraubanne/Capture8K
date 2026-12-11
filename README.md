# Capture8K

<img src="extension/icons/capture8k-mark.svg" width="88" align="right" alt="Icône Capture8K">

Enregistrez la partie visible d’une page web en PNG 4K ou 8K. Capture8K conserve les proportions et vérifie le résultat avant l’enregistrement. Il peut aussi envoyer la capture dans votre projet Premiere Pro.

**[Télécharger pour macOS](https://github.com/Coraubanne/Capture8K/releases/latest/download/Capture8K-macOS.zip)** · **[Télécharger pour Windows x64](https://github.com/Coraubanne/Capture8K/releases/latest/download/Capture8K-Windows-x64.zip)** · **[Télécharger pour Windows ARM64](https://github.com/Coraubanne/Capture8K/releases/latest/download/Capture8K-Windows-arm64.zip)**

[Dernière version](https://github.com/Coraubanne/Capture8K/releases/latest) · [Historique des versions](CHANGELOG.md) · [English](README.en.md)

Apple Silicon · macOS 13+ · Chrome 125+ ou Firefox 140+

Windows 10/11 · x64 ou ARM64 · Chrome, Edge ou Firefox

## Installer Capture8K

### Windows

Choisissez **x64** pour un PC Intel ou AMD, ou **ARM64** pour un PC Windows sur ARM. Extrayez le ZIP et lancez **Install Capture8K.cmd**. Le compagnon s’installe dans votre compte Windows. Suivez le [guide Windows](windows/README.md) pour charger l’extension dans votre navigateur, configurer Chrome si nécessaire et activer l’export Premiere Pro.

### macOS

1. Téléchargez le ZIP macOS ci-dessus et décompressez-le. Sur GitHub, **Code → Download ZIP** donne accès au code source.
2. Dans Terminal, placez-vous dans le dossier **Capture8K complet** et lancez `./install-macos.sh`. Le script installe l’application macOS et copie les extensions dans `~/Documents/Capture8K`.
3. Suivez les étapes correspondant à votre navigateur.

   | Navigateur | Configuration |
   | --- | --- |
   | Google Chrome | Ouvrez `chrome://extensions`, activez le **Mode développeur** et chargez le dossier `~/Documents/Capture8K/Chrome` avec **Charger l’extension non empaquetée**. Copiez l’identifiant affiché par Chrome, puis relancez `./install-macos.sh IDENTIFIANT_DE_L_EXTENSION` depuis le dossier de l’installateur. |
   | Firefox | Ouvrez `about:debugging#/runtime/this-firefox` et choisissez `~/Documents/Capture8K/Firefox/manifest.json` avec **Charger un module complémentaire temporaire**. Rechargez le module après avoir quitté puis relancé Firefox. |

## Faire une capture

Ouvrez une page, choisissez **4K** ou **8K** dans l’extension et cliquez sur **Capturer**. Le raccourci est `⌘⇧8` sur macOS et `Ctrl+Maj+8` sur Windows. La roue ouvre les réglages pour choisir le dossier d’enregistrement, la langue de l’interface et le son de fin.

Le grand côté du PNG mesure **3 840 px en 4K** ou **7 680 px en 8K**. Capture8K effectue un nouveau rendu de la zone visible avec le moteur du navigateur et conserve les proportions. Les images intégrées conservent le niveau de détail de leurs sources.

Les captures sont traitées localement. Le compagnon vérifie leurs dimensions et compare des images témoins avant d’écrire le PNG.

## Envoyer une capture vers Premiere Pro

Ouvrez un projet enregistré dans **Premiere Pro 25.6 ou ultérieur**, puis affichez **Fenêtre → Plug-ins UXP → Creator Bridge**. Dans Capture8K, choisissez **Premiere Pro** comme destination. La capture est enregistrée dans `Captures Capture8K` à côté du projet, puis Creator Bridge reçoit la demande d’import dans le panneau Projet. [Creator Bridge](https://github.com/Coraubanne/CreatorBridge)

## Mettre à jour

Ouvrez **Réglages → Chercher une mise à jour** dans l’extension. Sur macOS, le compagnon vérifie l’empreinte SHA-256 avant de remplacer l’app et les fichiers des extensions. Sur Windows, l’extension ouvre le téléchargement du nouvel installateur sur GitHub. Rechargez l’extension après l’installation. Lorsque Premiere Pro est la destination choisie, Capture8K vérifie aussi Creator Bridge séparément.

## Projet et assistance

- [Signaler un problème](https://github.com/Coraubanne/Capture8K/issues) · [Tests GitHub Actions](https://github.com/Coraubanne/Capture8K/actions/workflows/test.yml)
- Code source consultable sur GitHub. Tous droits réservés.

<details>
<summary>Architecture et tests</summary>

Les extensions se trouvent dans `extension/` et `extension-firefox/`. Les compagnons de messagerie native se trouvent dans `macos/` (Objective-C) et `windows/` (C#). Le panneau Creator Bridge est référencé comme sous-module dans `vendor/CreatorBridge`.

Chrome utilise `chrome.debugger` et `Page.captureScreenshot`. L’agent macOS peut relancer Chrome dans son mode de capture pour conserver la hauteur de la zone visible. Firefox utilise `tabs.captureVisibleTab` et le facteur d’échelle du moteur Gecko.

Les tests macOS utilisent Xcode et Node.js. Le paquet Windows se construit avec Python 3.11+ et le SDK .NET 10. GitHub Actions teste l’installateur et le compagnon Windows sur x64 et ARM64.

```sh
git submodule update --init
./macos/build.sh
node --test tests/test-background.mjs macos/Tests/test-native-host.mjs
```

Pour publier une version, joignez les ZIP versionnés et leurs fichiers SHA-256 à la release. Ajoutez les mêmes ZIP sous les noms `Capture8K-macOS.zip`, `Capture8K-Windows-x64.zip` et `Capture8K-Windows-arm64.zip` pour les liens de téléchargement direct. Les noms versionnés servent à la vérification des mises à jour dans l’extension.

</details>
