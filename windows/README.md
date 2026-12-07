# Capture8K pour Windows / Capture8K for Windows

## Français

1. Extrayez **tout** le ZIP dans un dossier. Ouvrez **Install Capture8K.cmd**. L’installation se fait dans votre compte Windows et ouvre le dossier `%LOCALAPPDATA%\Capture8K`. Sur Windows ARM, utilisez le ZIP ARM64. Sur un PC Intel ou AMD, utilisez le ZIP x64.
2. **Chrome ou Edge**. Dans `chrome://extensions` ou `edge://extensions`, activez le mode développeur, puis chargez le dossier **Chrome** avec **Charger l’extension non empaquetée**. La même installation sert à chaque profil du navigateur.
3. **Firefox**. Dans `about:debugging#/runtime/this-firefox`, cliquez sur **Charger un module complémentaire temporaire** et ouvrez **Firefox\manifest.json**. Rechargez-le à chaque redémarrage de Firefox.
4. Ouvrez une page web et cliquez sur l’extension. Le raccourci est **Ctrl+Maj+8**. Par défaut, les captures vont dans le dossier **Capture8K** de vos Téléchargements. La roue permet de choisir un autre dossier ou d’activer le son.

Si Chrome ou Edge affiche un bandeau de débogage qui déplace la page, Capture8K refuse la capture. Firefox effectue le rendu sans ce bandeau. Si vous préférez garder Chrome ou Edge, vous pouvez choisir l’option **Silent Debugging** dans `chrome://flags/#silent-debugger-extension-api` ou `edge://flags/#silent-debugger-extension-api`, puis relancer le navigateur. Ce réglage s’applique à toutes les extensions du navigateur. Capture8K ne le modifie pas.

Pour Premiere Pro 25.6+, installez le [CCX officiel de Creator Bridge](https://github.com/Coraubanne/CreatorBridge/releases/latest) avec Creative Cloud si le panneau manque. Ouvrez le panneau **Creator Bridge** et un projet enregistré, puis sélectionnez **Premiere Pro** dans Capture8K. Le PNG est conservé dans **Captures Capture8K** près du projet. Le message **Import Premiere en attente** confirme que le panneau a une demande à traiter.

Dans **Chercher une mise à jour**, le bouton Windows ouvre le téléchargement GitHub. Extrayez et lancez le nouvel installateur, puis rechargez l’extension dans le navigateur. Le dossier et l’identifiant de l’extension Chrome restent les mêmes. Sous Firefox, rechargez le module temporaire.

## English

1. Extract the **entire** ZIP. Open **Install Capture8K.cmd**. Setup installs per user and opens `%LOCALAPPDATA%\Capture8K`. Choose ARM64 on Windows ARM or x64 for an Intel or AMD PC.
2. **Chrome or Edge**. Open `chrome://extensions` or `edge://extensions`, enable Developer mode, then use **Load unpacked** to load the **Chrome** folder. Each browser profile can use the same installation.
3. **Firefox**. Open `about:debugging#/runtime/this-firefox`, choose **Load Temporary Add-on**, and open **Firefox\manifest.json**. Load it again after restarting Firefox.
4. Open a web page and click the extension. The shortcut is **Ctrl+Shift+8**. Screenshots go in the **Capture8K** folder inside Downloads by default. In settings, you can choose a different folder or enable the completion sound.

Chrome or Edge can display a debugging bar that resizes the page. Capture8K rejects the screenshot if the layout moves. Firefox can render the page without this bar. To keep using Chrome or Edge, you can turn on **Silent Debugging** at `chrome://flags/#silent-debugger-extension-api` or `edge://flags/#silent-debugger-extension-api` and restart the browser. The option applies to every extension in the browser. Capture8K leaves the browser setting untouched.

For Premiere Pro 25.6+, install the [official Creator Bridge CCX](https://github.com/Coraubanne/CreatorBridge/releases/latest) with Creative Cloud if you do not have the panel. Open the **Creator Bridge** panel and a saved project, then select **Premiere Pro** in Capture8K. The PNG is kept in **Captures Capture8K** next to the project. **Premiere import queued** means the panel has a request to process.

In **Check for updates**, the Windows button opens the GitHub download. Extract and run the new installer, then reload the browser extension. The Chrome folder and extension ID stay the same. In Firefox, load the temporary add-on again.
