namespace OotModStudio.Gui;

// The buttons: their full text, the short label they show and what they do (ja, fr, de, es, it, ko, zh-Hans, zh-Hant).
static partial class LocData
{
    internal static readonly Dictionary<string, (string Short, string Help)> Buttons = new(StringComparer.Ordinal)
    {
        ["Show the setting"] = ("Show Setting", "Scrolls to this setting further down the page."),
        ["More actions"] = ("More Actions", "Opens a menu with more things you can do here."),
        ["More library actions"] = ("More Library Actions", "Opens a menu with more things you can do with your mod library."),
        ["Browse…"] = ("Browse", "Pick a folder or file on your PC."),
        ["Export picked"] = ("Export", "Saves only the animations you picked."),
        ["Export all listed"] = ("Export All", "Saves every animation in the list."),
        ["Export all listed ({0})"] = ("Export All ({0})", "Saves every animation in the list."),
        ["Close"] = ("Close", "Closes this window."),
        ["Fitted"] = ("Fitted", "As tall as the character it replaces: everything is made bigger or smaller evenly."),
        ["Own height"] = ("Own height", "Keeps the file's own height. A tall model may reach through low places, and hands, held things, ledges and sitting don't line up as well."),
        ["Natural pose"] = ("Natural pose", "Lets it rest as it would in its own game: a band falls, a tail falls or lies out behind, a little way off the legs. Its length and shape stay."),
        ["As in file"] = ("As in file", "Leaves it exactly as it stands in the file."),
        ["Cancel"] = ("Cancel", "Stops without making further changes."),
        ["Export"] = ("Export", "Saves this as a mod you can use outside the studio."),
        ["Apply"] = ("Apply", "Makes this change."),
        ["Remove"] = ("Remove", "Takes this out."),
        ["Newer dump…"] = ("Dump…", "Pick the romfs folder or file of the updated game."),
        ["Scan"] = ("Scan", "Checks your mods against the new game version."),
        ["Dry run"] = ("Test", "Shows what would be fixed without changing anything."),
        ["Keep this picture"] = ("Keep", "Saves this picture so you can compare it later."),
        ["Look"] = ("Look", "Looks at the running game now."),
        ["Delete"] = ("Delete", "Deletes the selected item."),
        ["Delete all"] = ("Delete All", "Deletes every item in this list."),
        ["Try this fix"] = ("Try", "Applies the suggested fix so you can check the result."),
        ["Show picture"] = ("Show", "Shows the picture taken for this finding."),
        ["Ignore"] = ("Ignore", "Hides this finding."),
        ["Check mods for a game update…"] = ("Check Update…", "After a game update, checks your mods against the new version and offers fixes."),
        ["Use it for this item"] = ("Use", "Uses this file as the model for the item."),
        ["Keep waiting"] = ("Wait", "Lets the current job keep running."),
        ["Choose romfs…"] = ("Romfs…", "Pick the romfs folder of your own game dump."),
        ["Choose .nup…"] = (".nup…", "Pick a .nup game dump file."),
        ["Use the path above"] = ("Use Path", "Uses the game dump path typed in the box above."),
        ["Verify"] = ("Verify", "Checks that the dump file is complete and undamaged."),
        ["Extract all…"] = ("Extract…", "Unpacks every file of the dump into a folder."),
        ["Models + shaders…"] = ("Models…", "Unpacks only the models and shaders from the dump."),
        ["Browse in Models"] = ("View Models", "Lists the dump's models on the Files tab."),
        ["Add folder…"] = ("Add Folder…", "Adds a folder of models to the library."),
        ["Add .nup…"] = ("Add .nup…", "Adds a .nup dump as a source of models."),
        ["Add all mods"] = ("All Mods", "Adds every mod in your library as a source of models."),
        ["Refresh"] = ("Refresh", "Reads the list again."),
        ["Edit in Switch Toolbox"] = ("Edit", "Opens a copy of the model in Switch Toolbox."),
        ["Save to…"] = ("Save…", "Copies the selected models into a mod."),
        ["View original in Toolbox"] = ("Original", "Opens the game's unchanged model in Switch Toolbox."),
        ["Export to Blender (.glb)…"] = ("Blender…", "Saves the model as a .glb file for Blender."),
        ["Export decompressed…"] = ("Decompress…", "Saves the file uncompressed."),
        ["Export list as CSV…"] = ("CSV…", "Saves this list as a spreadsheet file."),
        ["Import FBX / glTF / OBJ…"] = ("Import…", "Brings in your own 3D model (FBX, glTF or OBJ) and fits it to a character."),
        ["Other folder…"] = ("Folder…", "Works in a mod folder outside your library."),
        ["Open folder"] = ("Open Folder", "Opens this folder in File Explorer."),
        ["Add edited file…"] = ("Add File…", "Puts a file you edited into the mod."),
        ["Edit selected in Toolbox"] = ("Edit", "Opens the selected file in Switch Toolbox."),
        ["Check"] = ("Check", "Checks the file for problems."),
        ["Re-apply game dictionary"] = ("Recompress", "Compresses the file again the way the game expects."),
        ["Add Eden…"] = ("Add Eden", "Adds the Eden emulator as a place to install mods."),
        ["Add Ryujinx…"] = ("Add Ryujinx", "Adds the Ryujinx emulator as a place to install mods."),
        ["Add Lichii…"] = ("Add Lichii", "Adds the Lichii emulator as a place to install mods."),
        ["Add custom folder…"] = ("Add Folder…", "Adds any folder as a place to install mods."),
        ["Change…"] = ("Change", "Picks a different one."),
        ["Import animation (FBX / glTF / Blend / HKX)…"] = ("Animation…", "Brings in an animation from a file for this character."),
        ["Import animation…"] = ("Animation…", "Brings in an animation from a file or from a game character."),
        ["Export ▾"] = ("Export ▾", "Saves this model in another format."),
        ["▸ Parts"] = ("▸ Parts", "Shows the model's parts so you can turn them on or off."),
        ["Rebuild"] = ("Rebuild", "Builds the mod again with your changes."),
        ["Add mod ▾"] = ("Add Mod ▾", "Adds a mod to your library: new, from a folder or from a file."),
        ["Add mod"] = ("Add Mod", "Adds a mod to your library."),
        ["Make it"] = ("Make", "Creates it now."),
        ["Work in this mod"] = ("Select", "Makes this the mod your changes are saved into."),
        ["Don't write"] = ("Skip", "Leaves the files unchanged."),
        ["Options…"] = ("Options", "Opens the animation import settings."),
        ["Clear this character's imports…"] = ("Clear…", "Puts back the game's own animations for this character."),
        ["Clear all imports…"] = ("Clear All…", "Puts back the game's own animations for every character."),
        ["Clear all characters' imports…"] = ("Clear All…", "Puts back the game's own animations for every character."),
        ["Clear imports…"] = ("Clear…", "Removes imported animations and restores the game's own."),
        ["↻ All"] = ("Reimport All", "Reimports the models of every mod with this version of the app."),
        ["Turn off all"] = ("Turn Off All", "Turns every mod off. Nothing is deleted."),
        ["Choose…"] = ("Choose", "Picks the program or folder yourself."),
        ["Automatic"] = ("Auto", "Lets the studio find it by itself."),
        ["Install again"] = ("Reinstall", "Installs your mods into the emulators once more."),
        ["Switch it off"] = ("Disable", "Turns this mod off."),
        ["Dismiss"] = ("Dismiss", "Removes this message."),
        ["Undo"] = ("Undo", "Takes back your last change."),
        ["Redo"] = ("Redo", "Brings back the change you undid."),
        ["↶  Undo"] = ("Undo", "Takes back your last change."),
        ["↷  Redo"] = ("Redo", "Brings back the change you undid."),
        ["↶ Undo"] = ("Undo", "Takes back your last change."),
        ["Locate…"] = ("Find…", "Shows the studio where the program is."),
        ["Its page"] = ("Website", "Opens the program's download page in your browser."),
        ["Create desktop shortcut"] = ("Shortcut", "Puts a shortcut to the studio on your desktop."),
        ["Update desktop shortcut"] = ("Shortcut", "Points the desktop shortcut at this copy of the studio."),
        ["Clean up now"] = ("Clean", "Deletes temporary files the studio can make again."),
        ["Check GitHub"] = ("Check", "Looks for newer versions of the required tools."),
        ["Update RESTBL data"] = ("Update", "Downloads the latest size-table data."),
        ["Reimport"] = ("Reimport", "Imports the models again with this version of the app."),
        ["Reimport 1 model"] = ("Reimport", "Imports this model again with this version of the app."),
        ["Reimport {0} models"] = ("Reimport ({0})", "Imports these models again with this version of the app."),
        ["Choose file…"] = ("File…", "Picks the file yourself."),
        ["Look in a folder…"] = ("Search…", "Searches a folder for the missing files."),
        ["Randomize all"] = ("Shuffle All", "Gives every unlocked sound a random sound of the same kind."),
        ["Reset all"] = ("Reset", "Puts everything that isn't locked back to the game's own."),
        ["Lock all"] = ("Lock", "Protects every sound from Shuffle and Reset."),
        ["Unlock all"] = ("Unlock", "Lets Shuffle and Reset change every sound again."),
        ["Import a file…"] = ("Import…", "Uses your own sound file for the selected sound."),
        ["Export .wav…"] = (".wav…", "Saves the game's own sound as a .wav file."),
        ["Export all…"] = ("Export All", "Saves every listed sound as .wav files."),
        ["Save choices"] = ("Save", "Keeps these choices in the working mod."),
        ["Reset"] = ("Reset", "Puts this back to how it was."),
        ["Auto-fit"] = ("Auto-fit", "Places the equipment to fit this body."),
        ["Save…"] = ("Save", "Saves your changes into the mod."),
        ["Save"] = ("Save", "Saves your changes into the mod."),
        ["More"] = ("More", "Shows more sliders."),
        ["Less"] = ("Less", "Shows fewer sliders."),
        ["Reset part"] = ("Reset Part", "Puts the selected part back to the game's colour."),
        ["Fit to this character"] = ("Fit", "Sizes the equipment to this character."),
        ["Put back ▾"] = ("Restore ▾", "Restores joints to where they were."),
        ["Poses ▾"] = ("Poses ▾", "Previews the skeleton in a test pose."),
        ["Save ▾"] = ("Save ▾", "Saves the joint changes into the mod."),
        ["From a 3D file…"] = ("3D File…", "Uses a model from your own 3D file."),
        ["Randomize"] = ("Shuffle", "Gives each unlocked action on this tab a random clip."),
        ["Lock"] = ("Lock", "Keeps this tab's actions from being shuffled."),
        ["Unlock"] = ("Unlock", "Lets Shuffle change this tab's actions again."),
        ["Use this model"] = ("Use", "Picks this game model."),
        ["Show"] = ("Show", "Points this out in the preview."),
        ["Try to correct"] = ("Correct", "Tries to fix this problem automatically."),
        ["Fix what can be fixed ({0})"] = ("Fix ({0})", "Fixes every problem that can be fixed automatically."),
        ["Show all {0}"] = ("All ({0})", "Lists every finding."),
        ["Pull in"] = ("Pull in", "Moves the clipping part inward so it stays inside the clothes."),
        ["Pause"] = ("Pause", "Stops the preview animation."),
        ["Play"] = ("Play", "Starts the preview animation."),
        ["Keep editing"] = ("Back", "Stays in this window to make more changes."),
        ["Show your model"] = ("Yours", "Shows your model in the preview again."),
        ["Show the game’s own"] = ("Original", "Shows the game's own model, to compare."),
        ["Show the game's own"] = ("Original", "Shows the game's own model, to compare."),
        ["Use {0}"] = ("Use {0}", "Picks the suggested character."),
        ["Back to automatic"] = ("Auto", "Lets the studio choose this material again."),
        ["Try again"] = ("Retry", "Runs the step once more."),
        ["Choose another file…"] = ("File…", "Picks a different file."),
        ["Save to {0}"] = ("Save", "Writes the model into the mod named in the tile."),
        ["Import"] = ("Import", "Brings the chosen files into the studio."),
        ["Go to Mods"] = ("Open Mods", "Opens the Mods tab."),
        ["Go to Workshop"] = ("Open Workshop", "Opens the Workshop."),
        ["Switch to {0}"] = ("Switch to {0}", "Changes back to that game."),
        ["Build mod"] = ("Build", "Makes the mod from your changes."),
        ["Add install folder…"] = ("Add Folder…", "Adds a folder where mods are installed."),
        ["Find installs"] = ("Find", "Looks for installed emulators and game folders."),
        ["Install"] = ("Install", "Copies the mod into the game's folder."),
        ["Folder"] = ("Folder", "Opens the mod's folder."),
        ["Open .zar / .gar / .cmb…"] = ("Open…", "Opens a 3DS game archive or model."),
        ["Replace selected texture with a PNG…"] = ("Replace…", "Puts your PNG picture in place of the selected texture."),
        ["Save the texture as PNG…"] = ("Save PNG…", "Saves the selected texture as a picture."),
        ["Add the edited file to the library"] = ("Add", "Puts the edited file into your mod library."),
        ["Add step"] = ("Add", "Adds this step to the schedule."),
        ["Back"] = ("Back", "Goes to the previous step."),
        ["‹ Back"] = ("Back", "Goes to the previous view."),
        ["Open a file…"] = ("Open…", "Opens an animation file from your PC."),
        ["Take one from a game character…"] = ("From Game…", "Takes a move from one of the game's characters."),
        ["Add it as a new animation instead"] = ("Add as New", "Keeps the old animation and adds this as an extra one."),
        ["Choose its skeleton…"] = ("Skeleton…", "Picks the skeleton file this animation was made for."),
        ["Convert an .hkx animation…"] = ("Convert .hkx…", "Turns a Havok .hkx file into a format the studio can read."),
        ["Import another"] = ("Another", "Starts over with another animation."),
        ["Show written files"] = ("Files", "Shows the files that were saved."),
        ["Go to"] = ("Go to", "Jumps to this change."),
        ["New line…"] = ("New Line…", "Writes a new line of dialogue."),
        ["Tags"] = ("Tags", "Shows the game's text codes."),
        ["Hide tags"] = ("Hide Tags", "Hides the game's text codes."),
        ["Revert line"] = ("Revert", "Puts this line back to how it was."),
        ["Fit to box"] = ("Fit", "Rewraps the line so it fits the game's text box."),
        ["Fit"] = ("Fit", "Rewraps the line so it fits the game's text box."),
        ["‹ Previous line"] = ("Previous", "Shows the line before this one."),
        ["Next line ›"] = ("Next", "Shows the line after this one."),
        ["Add line"] = ("Add Line", "Adds the new line."),
        ["List it under… ▾"] = ("Group ▾", "Chooses which list the character appears under."),
        ["⇄  Swap schedule…"] = ("Swap…", "Trades daily schedules with another character."),
        ["Pin below"] = ("Pin", "Keeps this day visible underneath while you open another."),
        ["Unpin"] = ("Unpin", "Removes the pinned day."),
        ["Show places"] = ("Places", "Shows where the character stands during the day."),
        ["Whole day"] = ("Day", "Zooms out to show the whole day."),
        ["Change"] = ("Change", "Applies this change to the step."),
        ["Keep a copy in storage"] = ("Store", "Saves a copy of this piece to use later."),
        ["Remove piece"] = ("Remove", "Takes this piece out of the schedule."),
        ["As text"] = ("Text", "Shows the day as a written list."),
        ["As steps"] = ("Timeline", "Shows the day as a timeline again."),
        ["Play at playhead"] = ("Play Here", "Plays this at the time marked on the timeline."),
        ["New node"] = ("Add Node", "Creates a new schedule piece."),
        ["Storage"] = ("Storage", "Opens the pieces you have kept."),
        ["♪ Open in Audio ›"] = ("Open in Audio", "Opens this sound on the Audio tab."),
        ["Move ◂ · {0} stored"] = ("Close Storage ({0})", "Closes the drawer."),
        ["Move ▸ · {0} stored"] = ("Open Storage ({0})", "Opens the drawer."),
        ["Move ◂"] = ("Close Storage", "Closes the drawer."),
        ["Move ▸"] = ("Open Storage", "Opens the drawer."),
        ["Change animation…"] = ("Animation…", "Picks what the character does in this step."),
        ["Change place…"] = ("Place…", "Moves where the character stands."),
        ["Lines here"] = ("Lines", "Shows what is said at this place."),
        ["New line here"] = ("Add Line", "Adds a line said at this place."),
        ["Remove this place"] = ("Remove", "Deletes this standing place."),
        ["Always use it"] = ("Always", "Makes the character always stand here."),
        ["Move it"] = ("Move", "Moves it to the chosen spot."),
        ["Save text"] = ("Save", "Writes the edited dialogue into the mod."),
        ["Replace"] = ("Replace", "Replaces this match."),
        ["Replace all ticked (0)"] = ("Replace (0)", "Replaces every ticked match."),
        ["Replace all ticked ({0})"] = ("Replace ({0})", "Replaces every ticked match."),
        ["Remove from all ticked ({0})"] = ("Remove ({0})", "Deletes the match from every ticked line."),
        ["‹ Back to characters"] = ("Back", "Returns to the character list."),
        ["Turn off Whole word"] = ("Any Part", "Also matches parts of words."),
        ["Turn off Match case"] = ("Any Case", "Ignores capital and small letters."),
        ["Swap"] = ("Swap", "Trades the two schedules."),
        ["Copy"] = ("Copy", "Copies the other character's schedule."),
        ["Lines…"] = ("Lines", "Shows what is said at this place."),
        ["Edit lines… (experimental)"] = ("Lines (Beta)", "Edits what is said at this place. This is experimental."),
        ["Lines… (experimental)"] = ("Lines (Beta)", "Shows what is said at this place. This is experimental."),
        ["Move here"] = ("Move", "Moves the character to this place."),
        ["Move {0} here"] = ("Move Here", "Moves the character to this place."),
        ["Also here"] = ("Add Here", "Puts the character here as well, keeping the old place."),
        ["Keep as is"] = ("Keep", "Leaves the load order unchanged."),
        ["Go to Characters"] = ("Open Characters", "Opens the Characters page."),
        ["Done"] = ("Done", "Closes this card."),
    };

    internal static readonly Dictionary<string, string[]> ButtonWords = new(StringComparer.Ordinal)
    {
        ["Show Setting"] = ["設定を表示", "Voir réglage", "Zeig Option", "Ver ajuste", "Mostra opzione", "설정 보기", "查看设置", "查看設定"],
        ["Close Storage ({0})"] = ["保管庫を閉じる ({0})", "Fermer stock ({0})", "Speicher zu ({0})", "Cerrar almacén ({0})", "Chiudi archivio ({0})", "보관함 닫기 ({0})", "关闭存储 ({0})", "關閉儲存區 ({0})"],
        ["Open Storage ({0})"] = ["保管庫を開く ({0})", "Ouvrir stock ({0})", "Speicher auf ({0})", "Abrir almacén ({0})", "Apri archivio ({0})", "보관함 열기 ({0})", "打开存储 ({0})", "開啟儲存區 ({0})"],
        ["Open in Audio"] = ["オーディオで開く", "Ouvrir dans Audio", "In Audio öffnen", "Abrir en Audio", "Apri in Audio", "오디오에서 열기", "在音频中打开", "在音訊中開啟"],
        ["More Actions"] = ["その他", "Plus d’actions", "Mehr", "Más", "Altro", "더보기", "更多", "更多"],
        ["More Library Actions"] = ["その他", "Plus", "Mehr", "Más", "Altro", "더보기", "更多", "更多"],
        ["Browse"] = ["参照", "Parcourir", "Durchsuchen", "Examinar", "Sfoglia", "찾아보기", "浏览", "瀏覽"],
        ["Export"] = ["書き出し", "Exporter", "Export", "Exportar", "Esporta", "내보내기", "导出", "匯出"],
        ["Export All"] = ["全出力", "Tout export.", "Alle export.", "Exportar todo", "Esporta tutto", "전체 출력", "全部导出", "全部匯出"],
        ["Export All ({0})"] = ["全出力 ({0})", "Tout ({0})", "Alle ({0})", "Exportar ({0})", "Esporta ({0})", "전체 출력 ({0})", "全部导出（{0}）", "全部匯出（{0}）"],
        ["Fitted"] = ["合わせる", "Ajuster", "Angepasst", "Ajustado", "Adattato", "맞춤", "适配", "配合"],
        ["Own height"] = ["元の身長", "Sa taille", "Eigene Größe", "Su altura", "Sua altezza", "원래 키", "原身高", "原身高"],
        ["Natural pose"] = ["自然な形", "Naturelle", "Natürlich", "Natural", "Naturale", "자연스럽게", "自然下垂", "自然下垂"],
        ["As in file"] = ["元のまま", "D’origine", "Wie Datei", "Original", "Originale", "원본 그대로", "保持原样", "保持原樣"],
        ["Close"] = ["閉じる", "Fermer", "Schließen", "Cerrar", "Chiudi", "닫기", "关闭", "關閉"],
        ["Cancel"] = ["中止", "Annuler", "Abbrechen", "Cancelar", "Annulla", "취소", "取消", "取消"],
        ["Apply"] = ["適用", "Appliquer", "Anwenden", "Aplicar", "Applica", "적용", "应用", "套用"],
        ["Remove"] = ["削除", "Retirer", "Entfernen", "Quitar", "Rimuovi", "제거", "移除", "移除"],
        ["Dump…"] = ["ダンプ…", "Dump…", "Dump…", "Volcado…", "Dump…", "덤프…", "转储…", "傾印…"],
        ["Scan"] = ["スキャン", "Analyser", "Scannen", "Analizar", "Analizza", "검사", "扫描", "掃描"],
        ["Test"] = ["試行", "Simuler", "Probelauf", "Probar", "Prova", "시험", "试运行", "試跑"],
        ["Keep"] = ["保持", "Garder", "Behalten", "Conservar", "Conserva", "보관", "保留", "保留"],
        ["Look"] = ["確認", "Regarder", "Ansehen", "Mirar", "Guarda", "보기", "查看", "查看"],
        ["Delete"] = ["削除", "Supprimer", "Löschen", "Eliminar", "Elimina", "삭제", "删除", "刪除"],
        ["Delete All"] = ["全削除", "Tout suppr.", "Alle löschen", "Borrar todo", "Svuota", "전체 삭제", "全部删除", "全部刪除"],
        ["Try"] = ["試す", "Essayer", "Testen", "Probar", "Prova", "적용해보기", "试用", "試用"],
        ["Show"] = ["表示", "Afficher", "Zeigen", "Ver", "Mostra", "사진", "看图", "看圖"],
        ["Ignore"] = ["無視", "Ignorer", "Ignorieren", "Ignorar", "Ignora", "무시", "忽略", "忽略"],
        ["Check Update…"] = ["更新確認…", "Vérif. MàJ…", "Update-Check…", "Revisar…", "Controlla…", "업뎃 확인…", "检查更新…", "檢查更新…"],
        ["Use"] = ["使う", "Utiliser", "Verwenden", "Usar", "Usa", "사용", "使用", "使用"],
        ["Wait"] = ["待つ", "Attendre", "Warten", "Esperar", "Attendi", "대기", "等待", "等待"],
        ["Romfs…"] = ["romfs…", "romfs…", "romfs…", "romfs…", "romfs…", "romfs…", "romfs…", "romfs…"],
        [".nup…"] = [".nup…", ".nup…", ".nup…", ".nup…", ".nup…", ".nup…", ".nup…", ".nup…"],
        ["Use Path"] = ["パス使用", "Valider", "Pfad nutzen", "Usar ruta", "Usa percorso", "경로 사용", "用此路径", "用此路徑"],
        ["Verify"] = ["検証", "Vérifier", "Prüfen", "Verificar", "Verifica", "검증", "验证", "驗證"],
        ["Extract…"] = ["展開…", "Extraire…", "Entpacken…", "Extraer…", "Estrai…", "추출…", "解包…", "解開…"],
        ["Models…"] = ["モデル…", "Modèles…", "Modelle…", "Modelos…", "Modelli…", "모델…", "模型…", "模型…"],
        ["View Models"] = ["モデル表示", "Voir modèles", "Modelle ansehen", "Ver modelos", "Vedi modelli", "모델 보기", "查看模型", "查看模型"],
        ["Add Folder…"] = ["フォルダー追加…", "Ajouter dossier…", "Ordner dazu…", "Añadir carpeta…", "Aggiungi cartella…", "폴더 추가…", "添加文件夹…", "新增資料夾…"],
        ["Add .nup…"] = [".nup追加…", "Ajouter .nup…", ".nup dazu…", "Añadir .nup…", "Aggiungi .nup…", ".nup 추가…", "添加 .nup…", "新增 .nup…"],
        ["All Mods"] = ["全MOD", "Tous mods", "Alle Mods", "Todos", "Tutte", "모든 모드", "所有模组", "所有模組"],
        ["Refresh"] = ["更新", "Actualiser", "Neu laden", "Actualizar", "Aggiorna", "새로고침", "刷新", "重新整理"],
        ["Edit"] = ["編集", "Modifier", "Bearbeiten", "Editar", "Modifica", "편집", "编辑", "編輯"],
        ["Save…"] = ["保存先…", "Vers mod…", "In Mod…", "Guardar…", "Salva in…", "저장 위치…", "保存…", "儲存…"],
        ["Original"] = ["原本", "Original", "Original", "Original", "Originale", "원본", "原版", "原版"],
        ["Blender…"] = ["Blender…", "Blender…", "Blender…", "Blender…", "Blender…", "Blender…", "Blender…", "Blender…"],
        ["Decompress…"] = ["解凍…", "Décompr.…", "Entpacken…", "Extraer…", "Estrai…", "압축 해제…", "解压…", "解壓縮…"],
        ["CSV…"] = ["CSV…", "CSV…", "CSV…", "CSV…", "CSV…", "CSV…", "CSV…", "CSV…"],
        ["Import…"] = ["読込…", "Importer…", "Import…", "Importar…", "Importa…", "가져오기…", "导入…", "匯入…"],
        ["Folder…"] = ["他の場所…", "Dossier…", "Ordner…", "Carpeta…", "Cartella…", "다른 폴더…", "文件夹…", "資料夾…"],
        ["Open Folder"] = ["開く", "Ouvrir", "Öffnen", "Abrir", "Apri", "폴더 열기", "打开目录", "開啟目錄"],
        ["Add File…"] = ["ファイル追加…", "Ajouter fichier…", "Datei dazu…", "Añadir archivo…", "Aggiungi file…", "파일 추가…", "添加文件…", "新增檔案…"],
        ["Check"] = ["チェック", "Vérifier", "Prüfen", "Revisar", "Controlla", "확인", "检查", "檢查"],
        ["Recompress"] = ["再圧縮", "Recompresser", "Neu packen", "Recomprimir", "Ricomprimi", "재압축", "重新压缩", "重新壓縮"],
        ["Add Eden"] = ["Eden追加", "Ajouter Eden", "Eden dazu", "Añadir Eden", "Aggiungi Eden", "Eden 추가", "添加 Eden", "新增 Eden"],
        ["Add Ryujinx"] = ["Ryujinx追加", "Ajouter Ryujinx", "Ryujinx dazu", "Añadir Ryujinx", "Aggiungi Ryujinx", "Ryujinx 추가", "添加 Ryujinx", "新增 Ryujinx"],
        ["Add Lichii"] = ["Lichii追加", "Ajouter Lichii", "Lichii dazu", "Añadir Lichii", "Aggiungi Lichii", "Lichii 추가", "添加 Lichii", "新增 Lichii"],
        ["Change"] = ["変更", "Changer", "Ändern", "Cambiar", "Cambia", "변경", "更换", "更換"],
        ["Animation…"] = ["モーション…", "Animation…", "Animation…", "Animación…", "Animazione…", "애니메이션…", "动画…", "動畫…"],
        ["Export ▾"] = ["出力 ▾", "Exporter ▾", "Export ▾", "Exportar ▾", "Esporta ▾", "출력 ▾", "导出 ▾", "匯出 ▾"],
        ["▸ Parts"] = ["▸ パーツ", "▸ Parties", "▸ Teile", "▸ Partes", "▸ Parti", "▸ 부위", "▸ 部件", "▸ 部件"],
        ["Rebuild"] = ["再ビルド", "Recréer", "Neu bauen", "Recrear", "Ricrea", "다시 빌드", "重建", "重建"],
        ["Add Mod ▾"] = ["MOD追加 ▾", "Ajouter mod ▾", "Mod dazu ▾", "Añadir mod ▾", "Aggiungi mod ▾", "모드 추가 ▾", "添加模组 ▾", "新增模組 ▾"],
        ["Add Mod"] = ["MOD追加", "Ajouter mod", "Mod dazu", "Añadir mod", "Aggiungi mod", "모드 추가", "添加模组", "新增模組"],
        ["Make"] = ["作成", "Créer", "Erstellen", "Crear", "Crea", "만들기", "生成", "製作"],
        ["Select"] = ["選択", "Choisir", "Wählen", "Elegir", "Seleziona", "선택", "选用", "選用"],
        ["Skip"] = ["書かない", "Ignorer", "Auslassen", "Omitir", "Salta", "건너뛰기", "跳过", "略過"],
        ["Options"] = ["設定", "Options", "Optionen", "Opciones", "Opzioni", "옵션", "选项", "選項"],
        ["Clear…"] = ["解除…", "Effacer…", "Leeren…", "Limpiar…", "Pulisci…", "해제…", "清除…", "清除…"],
        ["Clear All…"] = ["全解除…", "Vider tout…", "Alle leeren…", "Limpiar todo…", "Pulisci tutto…", "전체 해제…", "全部清除…", "全部清除…"],
        ["Reimport All"] = ["全て再読込", "Tout réimporter", "Alle neu laden", "Reimportar todo", "Reimporta tutto", "전체 다시 가져오기", "全部重新导入", "全部重新匯入"],
        ["Turn Off All"] = ["全てオフ", "Tout désactiver", "Alle aus", "Apagar todo", "Disattiva tutto", "모두 끄기", "全部关闭", "全部關閉"],
        ["Choose"] = ["選ぶ", "Choisir", "Wählen", "Elegir", "Scegli", "선택…", "选择", "選擇"],
        ["Auto"] = ["自動", "Auto", "Auto", "Auto", "Auto", "자동", "自动", "自動"],
        ["Reinstall"] = ["再導入", "Réinstaller", "Neu instal.", "Reinstalar", "Reinstalla", "재설치", "重装", "重裝"],
        ["Disable"] = ["無効化", "Désactiver", "Abschalten", "Desactivar", "Disattiva", "끄기", "停用", "停用"],
        ["Dismiss"] = ["閉じる", "Masquer", "Ausblenden", "Descartar", "Ignora", "닫기", "知道了", "知道了"],
        ["Undo"] = ["元に戻す", "Annuler", "Rückgängig", "Deshacer", "Annulla", "실행 취소", "撤销", "復原"],
        ["Redo"] = ["やり直し", "Rétablir", "Wiederholen", "Rehacer", "Ripeti", "다시 실행", "重做", "重做"],
        ["Find…"] = ["指定…", "Localiser…", "Suchen…", "Buscar…", "Trova…", "위치…", "定位…", "定位…"],
        ["Website"] = ["サイト", "Site web", "Website", "Sitio web", "Sito web", "웹사이트", "网站", "網站"],
        ["Shortcut"] = ["近道作成", "Raccourci", "Verknüpfung", "Atajo", "Collegamento", "바로가기", "快捷方式", "捷徑"],
        ["Clean"] = ["掃除", "Nettoyer", "Aufräumen", "Limpiar", "Pulisci", "정리", "清理", "清理"],
        ["Update"] = ["更新", "Actualiser", "Updaten", "Actualizar", "Aggiorna", "업데이트", "更新", "更新"],
        ["Reimport"] = ["再読込", "Réimporter", "Neuimport", "Reimportar", "Reimporta", "재가져오기", "重新导入", "重新匯入"],
        ["Reimport ({0})"] = ["再読込 ({0})", "Réimporter ({0})", "Neuimport ({0})", "Reimportar ({0})", "Reimporta ({0})", "재가져오기 ({0})", "重新导入（{0}）", "重新匯入（{0}）"],
        ["File…"] = ["ファイル…", "Fichier…", "Datei…", "Archivo…", "File…", "파일…", "文件…", "檔案…"],
        ["Search…"] = ["検索…", "Chercher…", "Suchen…", "Buscar…", "Cerca…", "검색…", "查找…", "尋找…"],
        ["Shuffle All"] = ["すべてシャッフル", "Tout mélanger", "Alle mischen", "Mezclar todo", "Mescola tutto", "모두 섞기", "全部打乱", "全部打亂"],
        ["Reset"] = ["リセット", "Réinit.", "Rücksetzen", "Restablecer", "Ripristina", "초기화", "重置", "重設"],
        ["Lock"] = ["ロック", "Bloquer", "Sperren", "Bloquear", "Blocca", "잠금", "锁定", "鎖定"],
        ["Unlock"] = ["解除", "Libérer", "Entsperren", "Liberar", "Sblocca", "잠금 해제", "解锁", "解鎖"],
        [".wav…"] = [".wav…", ".wav…", ".wav…", ".wav…", ".wav…", ".wav…", ".wav…", ".wav…"],
        ["Save"] = ["保存", "Enregistrer", "Speichern", "Guardar", "Salva", "저장", "保存", "儲存"],
        ["Auto-fit"] = ["自動調整", "Ajust. auto", "Auto-Fit", "Autoajustar", "Auto-adatta", "자동 맞춤", "自动适配", "自動套合"],
        ["More"] = ["詳細", "Plus", "Mehr", "Más", "Altro", "더보기", "更多", "更多"],
        ["Less"] = ["簡易", "Moins", "Weniger", "Menos", "Meno", "접기", "收起", "收合"],
        ["Reset Part"] = ["部位を戻す", "Réinit.", "Teil-Reset", "Restablecer", "Ripristina", "부위 초기화", "重置部件", "重設部件"],
        ["Fit"] = ["合わせる", "Ajuster", "Anpassen", "Ajustar", "Adatta", "맞추기", "适配", "套合"],
        ["Restore ▾"] = ["復元 ▾", "Rétablir ▾", "Zurück ▾", "Restaurar ▾", "Ripristina ▾", "복원 ▾", "还原 ▾", "還原 ▾"],
        ["Poses ▾"] = ["ポーズ ▾", "Poses ▾", "Posen ▾", "Poses ▾", "Pose ▾", "포즈 ▾", "姿势 ▾", "姿勢 ▾"],
        ["Save ▾"] = ["保存 ▾", "Enreg. ▾", "Speichern ▾", "Guardar ▾", "Salva ▾", "저장 ▾", "保存 ▾", "儲存 ▾"],
        ["3D File…"] = ["3D読込…", "Fichier 3D…", "3D-Datei…", "Archivo 3D…", "File 3D…", "3D 파일…", "3D 文件…", "3D 檔案…"],
        ["Shuffle"] = ["シャッフル", "Mélanger", "Mischen", "Mezclar", "Mescola", "섞기", "打乱", "打亂"],
        ["Correct"] = ["修正", "Corriger", "Korrigieren", "Corregir", "Correggi", "교정", "修正", "修正"],
        ["Fix ({0})"] = ["修正 ({0})", "Réparer ({0})", "Beheben ({0})", "Corregir ({0})", "Correggi ({0})", "수정 ({0})", "修复（{0}）", "修正（{0}）"],
        ["All ({0})"] = ["全件 ({0})", "Tout ({0})", "Alle ({0})", "Todos ({0})", "Tutte ({0})", "전체 ({0})", "全部（{0}）", "全部（{0}）"],
        ["Pull in"] = ["引込め", "Rentrer", "Einziehen", "Meter", "Rientra", "안으로", "内收", "內收"],
        ["Pause"] = ["一時停止", "Pause", "Pause", "Pausa", "Pausa", "일시정지", "暂停", "暫停"],
        ["Play"] = ["再生", "Lire", "Abspielen", "Reproducir", "Riproduci", "재생", "播放", "播放"],
        ["Back"] = ["戻る", "Continuer", "Bleiben", "Volver", "Indietro", "계속 편집", "返回", "返回"],
        ["Yours"] = ["自作", "Le vôtre", "Deins", "El tuyo", "Il tuo", "내 모델", "你的", "你的"],
        ["Use {0}"] = ["{0}を使う", "Choisir {0}", "{0} nutzen", "Usar {0}", "Usa {0}", "{0} 사용", "用 {0}", "用 {0}"],
        ["Retry"] = ["再試行", "Réessayer", "Wiederholen", "Reintentar", "Riprova", "재시도", "重试", "重試"],
        ["Import"] = ["読込", "Importer", "Importieren", "Importar", "Importa", "가져오기", "导入", "匯入"],
        ["Open Mods"] = ["MODを開く", "Voir mods", "Zu Mods", "Ver mods", "Apri mod", "모드 열기", "打开模组", "開啟模組"],
        ["Open Workshop"] = ["工房を開く", "Voir atelier", "Zur Werkstatt", "Ver taller", "Apri officina", "작업실 열기", "打开工作区", "開啟工作室"],
        ["Switch to {0}"] = ["{0}へ切替", "Aller à {0}", "Zu {0}", "Ir a {0}", "Passa a {0}", "{0} 전환", "切到 {0}", "切到 {0}"],
        ["Build"] = ["ビルド", "Créer", "Bauen", "Crear mod", "Crea mod", "빌드", "构建", "建置"],
        ["Find"] = ["検出", "Détecter", "Finden", "Detectar", "Rileva", "찾기", "查找", "尋找"],
        ["Install"] = ["導入", "Installer", "Installieren", "Instalar", "Installa", "설치", "安装", "安裝"],
        ["Folder"] = ["フォルダー", "Dossier", "Ordner", "Carpeta", "Cartella", "폴더", "文件夹", "資料夾"],
        ["Open…"] = ["開く…", "Ouvrir…", "Öffnen…", "Abrir…", "Apri…", "열기…", "打开…", "開啟…"],
        ["Replace…"] = ["置換…", "Remplacer…", "Ersetzen…", "Sustituir…", "Sostituisci…", "교체…", "替换…", "替換…"],
        ["Save PNG…"] = ["PNG保存…", "PNG…", "PNG…", "Guardar PNG…", "Salva PNG…", "PNG 저장…", "存 PNG…", "存 PNG…"],
        ["Add"] = ["追加", "Ajouter", "Hinzufügen", "Añadir", "Aggiungi", "추가", "添加", "新增"],
        ["From Game…"] = ["ゲームから…", "Du jeu…", "Aus Spiel…", "Del juego…", "Dal gioco…", "게임에서…", "从游戏…", "從遊戲…"],
        ["Add as New"] = ["新規追加", "Ajouter", "Als neu", "Como nueva", "Come nuova", "새로 추가", "另行新增", "另行新增"],
        ["Skeleton…"] = ["骨格…", "Squelette…", "Skelett…", "Esqueleto…", "Scheletro…", "뼈대…", "骨架…", "骨架…"],
        ["Convert .hkx…"] = [".hkx変換…", "Convertir .hkx…", ".hkx wandeln…", "Convertir .hkx…", "Converti .hkx…", ".hkx 변환…", "转换 .hkx…", "轉換 .hkx…"],
        ["Another"] = ["別を読込", "Une autre", "Weitere", "Otra", "Un'altra", "다른 것", "继续导入", "繼續匯入"],
        ["Files"] = ["ファイル", "Fichiers", "Dateien", "Archivos", "File", "파일", "文件", "檔案"],
        ["Go to"] = ["移動", "Aller à", "Gehe zu", "Ir", "Vai", "이동", "前往", "前往"],
        ["New Line…"] = ["新規台詞…", "Nouvelle réplique…", "Neue Zeile…", "Línea nueva…", "Nuova battuta…", "새 대사…", "新台词…", "新台詞…"],
        ["Tags"] = ["タグ", "Balises", "Tags", "Códigos", "Codici", "태그", "代码", "代碼"],
        ["Hide Tags"] = ["タグ非表示", "Masquer", "Tags aus", "Sin códigos", "Via codici", "태그 숨김", "隐藏代码", "隱藏代碼"],
        ["Revert"] = ["戻す", "Rétablir", "Zurücksetzen", "Revertir", "Ripristina", "되돌리기", "还原", "還原"],
        ["Previous"] = ["前へ", "Précédent", "Vorherige", "Anterior", "Precedente", "이전", "上一句", "上一句"],
        ["Next"] = ["次へ", "Suivant", "Nächste", "Siguiente", "Successiva", "다음", "下一句", "下一句"],
        ["Add Line"] = ["行を追加", "Ajouter réplique", "Zeile dazu", "Añadir línea", "Aggiungi battuta", "줄 추가", "添加台词", "新增台詞"],
        ["Group ▾"] = ["分類 ▾", "Groupe ▾", "Gruppe ▾", "Grupo ▾", "Gruppo ▾", "분류 ▾", "分组 ▾", "分組 ▾"],
        ["Swap…"] = ["交換…", "Échanger…", "Tauschen…", "Cambiar…", "Scambia…", "교환…", "交换…", "交換…"],
        ["Pin"] = ["固定", "Épingler", "Anheften", "Fijar", "Fissa", "고정", "固定", "釘選"],
        ["Unpin"] = ["固定解除", "Détacher", "Lösen", "Soltar", "Sgancia", "고정 해제", "取消固定", "取消釘選"],
        ["Places"] = ["場所", "Lieux", "Orte", "Lugares", "Luoghi", "장소", "地点", "地點"],
        ["Day"] = ["終日", "Journée", "Ganzer Tag", "Día", "Giorno", "하루 전체", "全天", "全天"],
        ["Store"] = ["保管", "Stocker", "Lagern", "Archivar", "Archivia", "보관", "存放", "存放"],
        ["Text"] = ["テキスト", "Texte", "Text", "Texto", "Testo", "텍스트", "文本", "文字"],
        ["Timeline"] = ["時系列", "Frise", "Zeitleiste", "Cronología", "Cronologia", "타임라인", "时间轴", "時間軸"],
        ["Play Here"] = ["ここで再生", "Lire ici", "Ab hier", "Probar aquí", "Prova qui", "여기 재생", "此处播放", "此處播放"],
        ["Add Node"] = ["ノード追加", "Ajouter nœud", "Knoten dazu", "Añadir nodo", "Aggiungi nodo", "노드 추가", "添加节点", "新增節點"],
        ["Storage"] = ["保管庫", "Stockage", "Speicher", "Almacén", "Archivio", "보관함", "存储", "儲存區"],
        ["Close Storage"] = ["保管庫を閉じる", "Fermer stock", "Speicher zu", "Cerrar almacén", "Chiudi archivio", "보관함 닫기", "关闭存储", "關閉儲存區"],
        ["Open Storage"] = ["保管庫を開く", "Ouvrir stock", "Speicher auf", "Abrir almacén", "Apri archivio", "보관함 열기", "打开存储", "開啟儲存區"],
        ["Place…"] = ["場所…", "Lieu…", "Ort…", "Lugar…", "Luogo…", "장소…", "地点…", "地點…"],
        ["Lines"] = ["台詞", "Répliques", "Zeilen", "Diálogos", "Battute", "대사", "台词", "台詞"],
        ["Always"] = ["常用", "Toujours", "Immer", "Siempre", "Sempre", "항상 사용", "固定使用", "固定使用"],
        ["Move"] = ["移動", "Déplacer", "Verschieben", "Mover", "Sposta", "옮기기", "移动", "移動"],
        ["Replace"] = ["置換", "Remplacer", "Ersetzen", "Reemplazar", "Sostituisci", "바꾸기", "替换", "取代"],
        ["Replace (0)"] = ["置換 (0)", "Remplacer (0)", "Ersetzen (0)", "Reemplazar (0)", "Sostituisci (0)", "바꾸기 (0)", "替换（0）", "取代（0）"],
        ["Replace ({0})"] = ["置換 ({0})", "Remplacer ({0})", "Ersetzen ({0})", "Reemplazar ({0})", "Sostituisci ({0})", "바꾸기 ({0})", "替换（{0}）", "取代（{0}）"],
        ["Remove ({0})"] = ["削除 ({0})", "Retirer ({0})", "Entfernen ({0})", "Quitar ({0})", "Rimuovi ({0})", "제거 ({0})", "移除（{0}）", "移除（{0}）"],
        ["Any Part"] = ["部分一致", "Partiel", "Wortteile", "Parcial", "Parziale", "부분 일치", "部分匹配", "部分符合"],
        ["Any Case"] = ["大小無視", "Toute casse", "Aa egal", "Ignorar Aa", "Ignora Aa", "대소무시", "忽略大小写", "忽略大小寫"],
        ["Swap"] = ["交換", "Échanger", "Tauschen", "Cambiar", "Scambia", "교환", "交换", "交換"],
        ["Copy"] = ["コピー", "Copier", "Kopieren", "Copiar", "Copia", "복사", "复制", "複製"],
        ["Lines (Beta)"] = ["台詞（β）", "Texte (bêta)", "Text (Beta)", "Líneas (beta)", "Battute (beta)", "대사(베타)", "台词（测试）", "台詞（測試）"],
        ["Move Here"] = ["ここへ移動", "Déplacer ici", "Hierher", "Traer aquí", "Sposta qui", "여기로 이동", "移到此处", "移到這裡"],
        ["Add Here"] = ["ここにも", "Aussi ici", "Auch hier", "También aquí", "Anche qui", "여기에도", "也在此", "也在此"],
        ["Open Characters"] = ["キャラを開く", "Voir persos", "Zu Figuren", "Ver personajes", "Apri personaggi", "캐릭터 열기", "打开角色", "開啟角色"],
        ["Done"] = ["完了", "Terminé", "Fertig", "Listo", "Fatto", "완료", "完成", "完成"],
    };

    static partial void AddButtons(Dictionary<string, string[]> t)
    {
        t.TryAdd("Scrolls to this setting further down the page.", ["ページ下のこの設定まで移動します。", "Fait défiler la page jusqu’à ce réglage.", "Scrollt weiter unten auf der Seite zu dieser Einstellung.", "Baja en la página hasta este ajuste.", "Scorre la pagina fino a questa impostazione.", "페이지 아래의 이 설정으로 이동합니다.", "滚动到页面下方的这项设置。", "捲動到頁面下方的這項設定。"]);
        t.TryAdd("Opens this sound on the Audio tab.", ["この音をオーディオタブで開きます。", "Ouvre ce son dans l’onglet Audio.", "Öffnet diesen Ton im Audio-Tab.", "Abre este sonido en la pestaña Audio.", "Apre questo suono nella scheda Audio.", "이 소리를 오디오 탭에서 엽니다.", "在音频标签页中打开此声音。", "在音訊分頁開啟此聲音。"]);
        t.TryAdd("Opens a menu with more things you can do here.", ["ここでできるその他の操作のメニューを開きます。", "Ouvre un menu avec d’autres actions possibles ici.", "Öffnet ein Menü mit weiteren Aktionen, die du hier ausführen kannst.", "Abre un menú con más cosas que puedes hacer aquí.", "Apre un menu con altre cose che puoi fare qui.", "여기에서 할 수 있는 다른 작업의 메뉴를 엽니다.", "打开菜单，显示此处的更多操作。", "開啟選單，顯示此處的更多操作。"]);
        t.TryAdd("Opens a menu with more things you can do with your mod library.", ["MODライブラリに対するその他の操作のメニューを開きます。", "Ouvre un menu avec d’autres actions pour votre bibliothèque de mods.", "Öffnet ein Menü mit weiteren Aktionen für deine Mod-Bibliothek.", "Abre un menú con más cosas que puedes hacer con tu biblioteca de mods.", "Apre un menu con altre cose che puoi fare con la tua libreria di mod.", "모드 라이브러리로 할 수 있는 다른 작업의 메뉴를 엽니다.", "打开菜单，显示模组库的更多操作。", "開啟選單，顯示模組庫的更多操作。"]);
        t.TryAdd("Pick a folder or file on your PC.", ["PC内のフォルダーまたはファイルを選びます。", "Choisissez un dossier ou un fichier sur votre PC.", "Wähle einen Ordner oder eine Datei auf deinem PC.", "Elige una carpeta o un archivo de tu PC.", "Scegli una cartella o un file sul tuo PC.", "PC에서 폴더나 파일을 선택합니다.", "在电脑上选择文件夹或文件。", "在電腦上選擇資料夾或檔案。"]);
        t.TryAdd("Saves only the animations you picked.", ["選んだアニメーションだけを保存します。", "Enregistre uniquement les animations choisies.", "Speichert nur die ausgewählten Animationen.", "Guarda solo las animaciones que has elegido.", "Salva solo le animazioni che hai scelto.", "선택한 애니메이션만 저장합니다.", "只保存你选中的动画。", "只儲存你選取的動畫。"]);
        t.TryAdd("Saves every animation in the list.", ["一覧にあるすべてのアニメーションを保存します。", "Enregistre toutes les animations de la liste.", "Speichert alle Animationen in der Liste.", "Guarda todas las animaciones de la lista.", "Salva tutte le animazioni dell'elenco.", "목록의 모든 애니메이션을 저장합니다.", "保存列表中的所有动画。", "儲存清單中的所有動畫。"]);
        t.TryAdd("Closes this window.", ["このウィンドウを閉じます。", "Ferme cette fenêtre.", "Schließt dieses Fenster.", "Cierra esta ventana.", "Chiude questa finestra.", "이 창을 닫습니다.", "关闭此窗口。", "關閉此視窗。"]);
        t.TryAdd("Stops without making further changes.", ["これ以上変更せずに中止します。", "Arrête sans faire d’autres changements.", "Bricht ab, ohne weitere Änderungen vorzunehmen.", "Se detiene sin hacer más cambios.", "Si ferma senza apportare altre modifiche.", "더 이상 변경하지 않고 중단합니다.", "停止操作，不再做任何更改。", "停止操作，不再做任何變更。"]);
        t.TryAdd("Saves this as a mod you can use outside the studio.", ["スタジオの外でも使えるMODとして保存します。", "Enregistre ceci comme un mod utilisable en dehors du studio.", "Speichert dies als Mod, den du außerhalb des Studios verwenden kannst.", "Guarda esto como un mod que puedes usar fuera del estudio.", "Salva questo come mod che puoi usare fuori dallo studio.", "스튜디오 밖에서도 쓸 수 있는 모드로 저장합니다.", "将其保存为可在本工具之外使用的模组。", "將其儲存為可在本工作室之外使用的模組。"]);
        t.TryAdd("Makes this change.", ["この変更を実行します。", "Effectue ce changement.", "Führt diese Änderung aus.", "Realiza este cambio.", "Esegue questa modifica.", "이 변경을 실행합니다.", "执行此更改。", "執行此變更。"]);
        t.TryAdd("Takes this out.", ["これを取り除きます。", "Retire cet élément.", "Nimmt diesen Eintrag heraus.", "Quita este elemento.", "Rimuove questo elemento.", "이것을 뺍니다.", "将其去掉。", "將其拿掉。"]);
        t.TryAdd("Pick the romfs folder or file of the updated game.", ["更新後のゲームのromfsフォルダーまたはファイルを選びます。", "Choisissez le dossier romfs ou le fichier du jeu mis à jour.", "Wähle den romfs-Ordner oder die Datei des aktualisierten Spiels.", "Elige la carpeta romfs o el archivo del juego actualizado.", "Scegli la cartella romfs o il file del gioco aggiornato.", "업데이트된 게임의 romfs 폴더나 파일을 선택합니다.", "选择更新后游戏的 romfs 文件夹或文件。", "選擇更新後遊戲的 romfs 資料夾或檔案。"]);
        t.TryAdd("Checks your mods against the new game version.", ["MODを新しいゲームバージョンに照らしてチェックします。", "Vérifie vos mods avec la nouvelle version du jeu.", "Prüft deine Mods mit der neuen Spielversion.", "Comprueba tus mods con la nueva versión del juego.", "Controlla le tue mod con la nuova versione del gioco.", "새 게임 버전에 맞춰 모드를 검사합니다.", "对照新的游戏版本检查你的模组。", "對照新的遊戲版本檢查你的模組。"]);
        t.TryAdd("Shows what would be fixed without changing anything.", ["何も変更せずに、修正される内容を表示します。", "Montre ce qui serait corrigé sans rien modifier.", "Zeigt, was repariert würde, ohne etwas zu ändern.", "Muestra lo que se corregiría sin cambiar nada.", "Mostra cosa verrebbe corretto senza modificare nulla.", "아무것도 바꾸지 않고 수정될 내용을 보여줍니다.", "显示会修复哪些内容，但不做任何更改。", "顯示會修正哪些內容，但不做任何變更。"]);
        t.TryAdd("Saves this picture so you can compare it later.", ["後で比較できるようにこの画像を保存します。", "Enregistre cette image pour pouvoir la comparer plus tard.", "Speichert dieses Bild, damit du es später vergleichen kannst.", "Guarda esta imagen para que puedas compararla más tarde.", "Salva questa immagine per poterla confrontare in seguito.", "나중에 비교할 수 있도록 이 사진을 저장합니다.", "保存这张图片，以便以后比较。", "儲存這張圖片，以便日後比較。"]);
        t.TryAdd("Looks at the running game now.", ["実行中のゲームを今の状態で確認します。", "Observe maintenant le jeu en cours d’exécution.", "Sieht sich jetzt das laufende Spiel an.", "Mira ahora el juego en ejecución.", "Guarda ora il gioco in esecuzione.", "실행 중인 게임을 지금 확인합니다.", "立即查看正在运行的游戏。", "立即查看執行中的遊戲。"]);
        t.TryAdd("Deletes the selected item.", ["選択した項目を削除します。", "Supprime l’élément sélectionné.", "Löscht den ausgewählten Eintrag.", "Elimina el elemento seleccionado.", "Elimina l'elemento selezionato.", "선택한 항목을 삭제합니다.", "删除所选项目。", "刪除所選項目。"]);
        t.TryAdd("Deletes every item in this list.", ["この一覧の項目をすべて削除します。", "Supprime tous les éléments de cette liste.", "Löscht alle Einträge in dieser Liste.", "Elimina todos los elementos de esta lista.", "Elimina tutti gli elementi di questo elenco.", "이 목록의 모든 항목을 삭제합니다.", "删除此列表中的所有项目。", "刪除此清單中的所有項目。"]);
        t.TryAdd("Applies the suggested fix so you can check the result.", ["提案された修正を適用して、結果を確認できるようにします。", "Applique la correction proposée pour que vous puissiez vérifier le résultat.", "Wendet die vorgeschlagene Reparatur an, damit du das Ergebnis prüfen kannst.", "Aplica la corrección sugerida para que puedas comprobar el resultado.", "Applica la correzione suggerita per permetterti di controllare il risultato.", "결과를 확인할 수 있도록 제안된 수정을 적용합니다.", "应用建议的修复，以便查看结果。", "套用建議的修正，以便查看結果。"]);
        t.TryAdd("Shows the picture taken for this finding.", ["この検出結果で撮影した画像を表示します。", "Affiche l’image prise pour ce problème détecté.", "Zeigt das Bild, das zu diesem Befund aufgenommen wurde.", "Muestra la imagen tomada para este hallazgo.", "Mostra l'immagine acquisita per questa segnalazione.", "이 발견 항목에 대해 찍은 사진을 보여줍니다.", "显示为此问题截取的图片。", "顯示為此問題擷取的圖片。"]);
        t.TryAdd("Hides this finding.", ["この検出結果を非表示にします。", "Masque ce problème détecté.", "Blendet diesen Befund aus.", "Oculta este hallazgo.", "Nasconde questa segnalazione.", "이 발견 항목을 숨깁니다.", "隐藏此问题。", "隱藏此問題。"]);
        t.TryAdd("After a game update, checks your mods against the new version and offers fixes.", ["ゲーム更新後にMODを新バージョンに照らしてチェックし、修正を提案します。", "Après une mise à jour du jeu, vérifie vos mods avec la nouvelle version et propose des corrections.", "Prüft nach einem Spiel-Update deine Mods mit der neuen Version und bietet Reparaturen an.", "Tras una actualización del juego, comprueba tus mods con la nueva versión y ofrece correcciones.", "Dopo un aggiornamento del gioco, controlla le tue mod con la nuova versione e propone correzioni.", "게임 업데이트 후 새 버전에 맞춰 모드를 검사하고 수정 방법을 제안합니다.", "游戏更新后，对照新版本检查你的模组并提供修复。", "遊戲更新後，對照新版本檢查你的模組並提供修正。"]);
        t.TryAdd("Uses this file as the model for the item.", ["このファイルをアイテムのモデルとして使います。", "Utilise ce fichier comme modèle pour l’objet.", "Verwendet diese Datei als Modell für den Gegenstand.", "Usa este archivo como modelo del objeto.", "Usa questo file come modello per l'oggetto.", "이 파일을 아이템의 모델로 사용합니다.", "将此文件用作该物品的模型。", "將此檔案用作該物品的模型。"]);
        t.TryAdd("Lets the current job keep running.", ["現在の処理をそのまま続けます。", "Laisse la tâche en cours continuer.", "Lässt den aktuellen Vorgang weiterlaufen.", "Deja que la tarea actual siga ejecutándose.", "Lascia proseguire l'operazione in corso.", "현재 작업을 계속 실행합니다.", "让当前任务继续运行。", "讓目前的工作繼續執行。"]);
        t.TryAdd("Pick the romfs folder of your own game dump.", ["自分で吸い出したゲームのromfsフォルダーを選びます。", "Choisissez le dossier romfs de votre propre dump du jeu.", "Wähle den romfs-Ordner deines eigenen Spiel-Dumps.", "Elige la carpeta romfs de tu propio volcado del juego.", "Scegli la cartella romfs del tuo dump del gioco.", "직접 덤프한 게임의 romfs 폴더를 선택합니다.", "选择你自己的游戏转储的 romfs 文件夹。", "選擇你自己的遊戲傾印的 romfs 資料夾。"]);
        t.TryAdd("Pick a .nup game dump file.", [".nup形式のゲームダンプファイルを選びます。", "Choisissez un fichier de dump de jeu .nup.", "Wähle eine .nup-Datei mit einem Spiel-Dump.", "Elige un archivo .nup de volcado del juego.", "Scegli un file di dump del gioco .nup.", ".nup 게임 덤프 파일을 선택합니다.", "选择一个 .nup 游戏转储文件。", "選擇一個 .nup 遊戲傾印檔案。"]);
        t.TryAdd("Uses the game dump path typed in the box above.", ["上の欄に入力したゲームダンプのパスを使います。", "Utilise le chemin du dump saisi dans le champ ci-dessus.", "Verwendet den Dump-Pfad aus dem Feld oben.", "Usa la ruta del volcado del juego escrita en el cuadro de arriba.", "Usa il percorso del dump del gioco digitato nella casella in alto.", "위 입력란에 적은 게임 덤프 경로를 사용합니다.", "使用在上方框中输入的游戏转储路径。", "使用在上方欄位中輸入的遊戲傾印路徑。"]);
        t.TryAdd("Checks that the dump file is complete and undamaged.", ["ダンプファイルに欠けや破損がないか確認します。", "Vérifie que le fichier dump est complet et intact.", "Prüft, ob die Dump-Datei vollständig und unbeschädigt ist.", "Comprueba que el archivo de volcado esté completo y sin daños.", "Controlla che il file di dump sia completo e non danneggiato.", "덤프 파일이 빠짐없고 손상되지 않았는지 확인합니다.", "检查转储文件是否完整且未损坏。", "檢查傾印檔案是否完整且未損毀。"]);
        t.TryAdd("Unpacks every file of the dump into a folder.", ["ダンプ内の全ファイルをフォルダーに展開します。", "Extrait tous les fichiers du dump dans un dossier.", "Entpackt alle Dateien des Dumps in einen Ordner.", "Extrae todos los archivos del volcado en una carpeta.", "Estrae tutti i file del dump in una cartella.", "덤프의 모든 파일을 폴더에 풉니다.", "将转储中的所有文件解包到一个文件夹。", "將傾印中的所有檔案解開到一個資料夾。"]);
        t.TryAdd("Unpacks only the models and shaders from the dump.", ["ダンプからモデルとシェーダーだけを展開します。", "Extrait uniquement les modèles et les shaders du dump.", "Entpackt nur die Modelle und Shader aus dem Dump.", "Extrae del volcado solo los modelos y los shaders.", "Estrae dal dump solo i modelli e gli shader.", "덤프에서 모델과 셰이더만 풉니다.", "只解包转储中的模型和着色器。", "只解開傾印中的模型和著色器。"]);
        t.TryAdd("Lists the dump's models on the Files tab.", ["ダンプ内のモデルをファイルタブに一覧表示します。", "Liste les modèles du dump dans l’onglet Fichiers.", "Listet die Modelle des Dumps im Tab „Dateien“ auf.", "Muestra los modelos del volcado en la pestaña Archivos.", "Elenca i modelli del dump nella scheda File.", "덤프의 모델을 파일 탭에 나열합니다.", "在“文件”标签页上列出转储中的模型。", "在「檔案」分頁上列出傾印中的模型。"]);
        t.TryAdd("Adds a folder of models to the library.", ["モデルのフォルダーをライブラリに追加します。", "Ajoute un dossier de modèles à la bibliothèque.", "Fügt der Bibliothek einen Ordner mit Modellen hinzu.", "Añade una carpeta de modelos a la biblioteca.", "Aggiunge una cartella di modelli alla libreria.", "모델 폴더를 라이브러리에 추가합니다.", "将一个模型文件夹添加到库中。", "將一個模型資料夾新增至模組庫。"]);
        t.TryAdd("Adds a .nup dump as a source of models.", [".nupダンプをモデルの読み込み元として追加します。", "Ajoute un dump .nup comme source de modèles.", "Fügt einen .nup-Dump als Modellquelle hinzu.", "Añade un volcado .nup como fuente de modelos.", "Aggiunge un dump .nup come fonte di modelli.", ".nup 덤프를 모델 원본으로 추가합니다.", "添加一个 .nup 转储作为模型来源。", "新增一個 .nup 傾印作為模型來源。"]);
        t.TryAdd("Adds every mod in your library as a source of models.", ["ライブラリの全MODをモデルの読み込み元として追加します。", "Ajoute tous les mods de votre bibliothèque comme sources de modèles.", "Fügt alle Mods deiner Bibliothek als Modellquellen hinzu.", "Añade todos los mods de tu biblioteca como fuentes de modelos.", "Aggiunge tutte le mod della libreria come fonti di modelli.", "라이브러리의 모든 모드를 모델 원본으로 추가합니다.", "将库中的所有模组添加为模型来源。", "將模組庫中的所有模組新增為模型來源。"]);
        t.TryAdd("Reads the list again.", ["一覧を読み込み直します。", "Relit la liste.", "Liest die Liste erneut ein.", "Vuelve a leer la lista.", "Rilegge l'elenco.", "목록을 다시 읽습니다.", "重新读取列表。", "重新讀取清單。"]);
        t.TryAdd("Opens a copy of the model in Switch Toolbox.", ["モデルのコピーをSwitch Toolboxで開きます。", "Ouvre une copie du modèle dans Switch Toolbox.", "Öffnet eine Kopie des Modells in Switch Toolbox.", "Abre una copia del modelo en Switch Toolbox.", "Apre una copia del modello in Switch Toolbox.", "모델의 사본을 Switch Toolbox에서 엽니다.", "在 Switch Toolbox 中打开模型的副本。", "在 Switch Toolbox 中開啟模型的副本。"]);
        t.TryAdd("Copies the selected models into a mod.", ["選択したモデルをMODにコピーします。", "Copie les modèles sélectionnés dans un mod.", "Kopiert die ausgewählten Modelle in einen Mod.", "Copia los modelos seleccionados en un mod.", "Copia i modelli selezionati in una mod.", "선택한 모델을 모드에 복사합니다.", "将所选模型复制到模组中。", "將所選模型複製到模組中。"]);
        t.TryAdd("Opens the game's unchanged model in Switch Toolbox.", ["ゲームの未変更モデルをSwitch Toolboxで開きます。", "Ouvre le modèle inchangé du jeu dans Switch Toolbox.", "Öffnet das unveränderte Modell des Spiels in Switch Toolbox.", "Abre el modelo sin cambios del juego en Switch Toolbox.", "Apre in Switch Toolbox il modello non modificato del gioco.", "게임의 변경되지 않은 모델을 Switch Toolbox에서 엽니다.", "在 Switch Toolbox 中打开游戏未改动的模型。", "在 Switch Toolbox 中開啟遊戲未更動的模型。"]);
        t.TryAdd("Saves the model as a .glb file for Blender.", ["モデルをBlender用の.glbファイルとして保存します。", "Enregistre le modèle en fichier .glb pour Blender.", "Speichert das Modell als .glb-Datei für Blender.", "Guarda el modelo como archivo .glb para Blender.", "Salva il modello come file .glb per Blender.", "모델을 Blender용 .glb 파일로 저장합니다.", "将模型保存为供 Blender 使用的 .glb 文件。", "將模型儲存為供 Blender 使用的 .glb 檔案。"]);
        t.TryAdd("Saves the file uncompressed.", ["ファイルを非圧縮で保存します。", "Enregistre le fichier sans compression.", "Speichert die Datei unkomprimiert.", "Guarda el archivo sin comprimir.", "Salva il file non compresso.", "파일을 압축하지 않은 상태로 저장합니다.", "以未压缩形式保存文件。", "以未壓縮形式儲存檔案。"]);
        t.TryAdd("Saves this list as a spreadsheet file.", ["この一覧を表計算ファイルとして保存します。", "Enregistre cette liste dans un fichier de tableur.", "Speichert diese Liste als Tabellendatei.", "Guarda esta lista como archivo de hoja de cálculo.", "Salva questo elenco come file per fogli di calcolo.", "이 목록을 스프레드시트 파일로 저장합니다.", "将此列表保存为电子表格文件。", "將此清單儲存為試算表檔案。"]);
        t.TryAdd("Brings in your own 3D model (FBX, glTF or OBJ) and fits it to a character.", ["自分の3Dモデル（FBX、glTF、OBJ）を読み込み、キャラクターに合わせます。", "Importe votre propre modèle 3D (FBX, glTF ou OBJ) et l’adapte à un personnage.", "Importiert dein eigenes 3D-Modell (FBX, glTF oder OBJ) und passt es an einen Charakter an.", "Trae tu propio modelo 3D (FBX, glTF u OBJ) y lo ajusta a un personaje.", "Importa un tuo modello 3D (FBX, glTF o OBJ) e lo adatta a un personaggio.", "직접 만든 3D 모델(FBX, glTF, OBJ)을 가져와 캐릭터에 맞춥니다.", "导入你自己的 3D 模型（FBX、glTF 或 OBJ）并适配到角色。", "匯入你自己的 3D 模型（FBX、glTF 或 OBJ）並套合到角色。"]);
        t.TryAdd("Works in a mod folder outside your library.", ["ライブラリ外のMODフォルダーで作業します。", "Permet de travailler dans un dossier de mod hors de votre bibliothèque.", "Arbeitet in einem Mod-Ordner außerhalb deiner Bibliothek.", "Trabaja en una carpeta de mod fuera de tu biblioteca.", "Lavora in una cartella di mod esterna alla libreria.", "라이브러리 밖의 모드 폴더에서 작업합니다.", "在模组库之外的模组文件夹中工作。", "在模組庫以外的模組資料夾中作業。"]);
        t.TryAdd("Opens this folder in File Explorer.", ["このフォルダーをエクスプローラーで開きます。", "Ouvre ce dossier dans l’Explorateur de fichiers.", "Öffnet diesen Ordner im Datei-Explorer.", "Abre esta carpeta en el Explorador de archivos.", "Apre questa cartella in Esplora file.", "이 폴더를 파일 탐색기에서 엽니다.", "在文件资源管理器中打开此文件夹。", "在檔案總管中開啟此資料夾。"]);
        t.TryAdd("Puts a file you edited into the mod.", ["自分で編集したファイルをMODに入れます。", "Ajoute au mod un fichier que vous avez modifié.", "Fügt eine von dir bearbeitete Datei in den Mod ein.", "Mete en el mod un archivo que hayas editado.", "Inserisce nella mod un file che hai modificato.", "편집한 파일을 모드에 넣습니다.", "将你编辑过的文件放入模组。", "將你編輯過的檔案放入模組。"]);
        t.TryAdd("Opens the selected file in Switch Toolbox.", ["選択したファイルをSwitch Toolboxで開きます。", "Ouvre le fichier sélectionné dans Switch Toolbox.", "Öffnet die ausgewählte Datei in Switch Toolbox.", "Abre el archivo seleccionado en Switch Toolbox.", "Apre il file selezionato in Switch Toolbox.", "선택한 파일을 Switch Toolbox에서 엽니다.", "在 Switch Toolbox 中打开所选文件。", "在 Switch Toolbox 中開啟所選檔案。"]);
        t.TryAdd("Checks the file for problems.", ["ファイルに問題がないか確認します。", "Recherche des problèmes dans le fichier.", "Prüft die Datei auf Probleme.", "Comprueba si el archivo tiene problemas.", "Controlla se il file presenta problemi.", "파일에 문제가 있는지 확인합니다.", "检查文件是否有问题。", "檢查檔案是否有問題。"]);
        t.TryAdd("Compresses the file again the way the game expects.", ["ゲームが想定する形式でファイルを圧縮し直します。", "Compresse à nouveau le fichier comme le jeu l’attend.", "Komprimiert die Datei erneut so, wie das Spiel es erwartet.", "Vuelve a comprimir el archivo como lo espera el juego.", "Comprime di nuovo il file come il gioco si aspetta.", "게임이 요구하는 방식으로 파일을 다시 압축합니다.", "按游戏要求的方式重新压缩文件。", "依遊戲要求的方式重新壓縮檔案。"]);
        t.TryAdd("Adds the Eden emulator as a place to install mods.", ["EdenエミュレータをMODのインストール先として追加します。", "Ajoute l’émulateur Eden comme destination d’installation des mods.", "Fügt den Emulator Eden als Installationsziel für Mods hinzu.", "Añade el emulador Eden como lugar donde instalar mods.", "Aggiunge l'emulatore Eden come destinazione per installare le mod.", "Eden 에뮬레이터를 모드 설치 위치로 추가합니다.", "将 Eden 模拟器添加为模组安装位置。", "將 Eden 模擬器新增為模組安裝位置。"]);
        t.TryAdd("Adds the Ryujinx emulator as a place to install mods.", ["RyujinxエミュレータをMODのインストール先として追加します。", "Ajoute l’émulateur Ryujinx comme destination d’installation des mods.", "Fügt den Emulator Ryujinx als Installationsziel für Mods hinzu.", "Añade el emulador Ryujinx como lugar donde instalar mods.", "Aggiunge l'emulatore Ryujinx come destinazione per installare le mod.", "Ryujinx 에뮬레이터를 모드 설치 위치로 추가합니다.", "将 Ryujinx 模拟器添加为模组安装位置。", "將 Ryujinx 模擬器新增為模組安裝位置。"]);
        t.TryAdd("Adds the Lichii emulator as a place to install mods.", ["LichiiエミュレータをMODのインストール先として追加します。", "Ajoute l’émulateur Lichii comme destination d’installation des mods.", "Fügt den Emulator Lichii als Installationsziel für Mods hinzu.", "Añade el emulador Lichii como lugar donde instalar mods.", "Aggiunge l'emulatore Lichii come destinazione per installare le mod.", "Lichii 에뮬레이터를 모드 설치 위치로 추가합니다.", "将 Lichii 模拟器添加为模组安装位置。", "將 Lichii 模擬器新增為模組安裝位置。"]);
        t.TryAdd("Adds any folder as a place to install mods.", ["任意のフォルダーをMODのインストール先として追加します。", "Ajoute n’importe quel dossier comme destination d’installation des mods.", "Fügt einen beliebigen Ordner als Installationsziel für Mods hinzu.", "Añade cualquier carpeta como lugar donde instalar mods.", "Aggiunge una cartella qualsiasi come destinazione per installare le mod.", "원하는 폴더를 모드 설치 위치로 추가합니다.", "将任意文件夹添加为模组安装位置。", "將任意資料夾新增為模組安裝位置。"]);
        t.TryAdd("Picks a different one.", ["別のものを選びます。", "Permet d’en choisir un autre.", "Wählt etwas anderes aus.", "Elige otro distinto.", "Ne sceglie un altro.", "다른 것을 선택합니다.", "另选一个。", "另選一個。"]);
        t.TryAdd("Brings in an animation from a file for this character.", ["このキャラクター用のアニメーションをファイルから読み込みます。", "Importe depuis un fichier une animation pour ce personnage.", "Importiert eine Animation für diesen Charakter aus einer Datei.", "Trae una animación desde un archivo para este personaje.", "Importa da un file un'animazione per questo personaggio.", "이 캐릭터용 애니메이션을 파일에서 가져옵니다.", "从文件中为此角色导入动画。", "從檔案為此角色匯入動畫。"]);
        t.TryAdd("Brings in an animation from a file or from a game character.", ["ファイルまたはゲームのキャラクターからアニメーションを取り込みます。", "Importe une animation depuis un fichier ou un personnage du jeu.", "Importiert eine Animation aus einer Datei oder von einem Spielcharakter.", "Trae una animación desde un archivo o desde un personaje del juego.", "Importa un'animazione da un file o da un personaggio del gioco.", "파일이나 게임 캐릭터에서 애니메이션을 가져옵니다.", "从文件或游戏角色导入动画。", "從檔案或遊戲角色匯入動畫。"]);
        t.TryAdd("Saves this model in another format.", ["このモデルを別の形式で保存します。", "Enregistre ce modèle dans un autre format.", "Speichert dieses Modell in einem anderen Format.", "Guarda este modelo en otro formato.", "Salva questo modello in un altro formato.", "이 모델을 다른 형식으로 저장합니다.", "以其他格式保存此模型。", "以其他格式儲存此模型。"]);
        t.TryAdd("Shows the model's parts so you can turn them on or off.", ["モデルのパーツを表示し、オン・オフを切り替えられるようにします。", "Affiche les parties du modèle pour les activer ou les désactiver.", "Zeigt die Teile des Modells, damit du sie ein- oder ausschalten kannst.", "Muestra las partes del modelo para que puedas activarlas o desactivarlas.", "Mostra le parti del modello per poterle attivare o disattivare.", "켜고 끌 수 있도록 모델의 부위를 보여줍니다.", "显示模型的部件，以便开启或关闭它们。", "顯示模型的部件，以便開啟或關閉。"]);
        t.TryAdd("Builds the mod again with your changes.", ["変更を反映してMODを作り直します。", "Crée à nouveau le mod avec vos changements.", "Baut den Mod mit deinen Änderungen neu.", "Vuelve a generar el mod con tus cambios.", "Genera di nuovo la mod con le tue modifiche.", "변경 사항을 반영해 모드를 다시 만듭니다.", "用你的更改重新构建模组。", "用你的變更重新建置模組。"]);
        t.TryAdd("Adds a mod to your library: new, from a folder or from a file.", ["新規、フォルダー、ファイルのいずれかからMODをライブラリに追加します。", "Ajoute un mod à votre bibliothèque : nouveau, depuis un dossier ou depuis un fichier.", "Fügt deiner Bibliothek einen Mod hinzu: neu, aus einem Ordner oder aus einer Datei.", "Añade un mod a tu biblioteca: nuevo, desde una carpeta o desde un archivo.", "Aggiunge una mod alla libreria: nuova, da una cartella o da un file.", "새로 만들거나 폴더 또는 파일에서 모드를 라이브러리에 추가합니다.", "向库中添加模组：新建、从文件夹或从文件。", "將模組新增至模組庫：全新建立、從資料夾或從檔案。"]);
        t.TryAdd("Adds a mod to your library.", ["MODをライブラリに追加します。", "Ajoute un mod à votre bibliothèque.", "Fügt deiner Bibliothek einen Mod hinzu.", "Añade un mod a tu biblioteca.", "Aggiunge una mod alla libreria.", "라이브러리에 모드를 추가합니다.", "向库中添加一个模组。", "將一個模組新增至模組庫。"]);
        t.TryAdd("Creates it now.", ["今すぐ作成します。", "Le crée maintenant.", "Erstellt es jetzt.", "Lo crea ahora.", "Lo crea subito.", "지금 만듭니다.", "立即创建。", "立即建立。"]);
        t.TryAdd("Makes this the mod your changes are saved into.", ["変更の保存先をこのMODにします。", "Fait de ce mod celui où vos changements sont enregistrés.", "Macht diesen Mod zu dem, in dem deine Änderungen gespeichert werden.", "Convierte este en el mod donde se guardan tus cambios.", "Rende questa la mod in cui vengono salvate le tue modifiche.", "이 모드를 변경 사항이 저장되는 모드로 지정합니다.", "将此模组设为保存更改的目标。", "將此模組設為儲存變更的目標。"]);
        t.TryAdd("Leaves the files unchanged.", ["ファイルを変更せずに残します。", "Laisse les fichiers inchangés.", "Lässt die Dateien unverändert.", "Deja los archivos sin cambios.", "Lascia i file invariati.", "파일을 바꾸지 않고 그대로 둡니다.", "保持文件不变。", "保持檔案不變。"]);
        t.TryAdd("Opens the animation import settings.", ["アニメーション読み込みの設定を開きます。", "Ouvre les réglages d’importation d’animation.", "Öffnet die Einstellungen für den Animationsimport.", "Abre los ajustes de importación de animaciones.", "Apre le impostazioni di importazione delle animazioni.", "애니메이션 가져오기 설정을 엽니다.", "打开动画导入设置。", "開啟動畫匯入設定。"]);
        t.TryAdd("Puts back the game's own animations for this character.", ["このキャラクターのアニメーションをゲーム本来のものに戻します。", "Rétablit les animations d’origine du jeu pour ce personnage.", "Stellt für diesen Charakter die Animationen des Spiels wieder her.", "Restaura las animaciones propias del juego para este personaje.", "Ripristina le animazioni originali del gioco per questo personaggio.", "이 캐릭터의 애니메이션을 게임 원래의 것으로 되돌립니다.", "为此角色恢复游戏原版动画。", "為此角色還原遊戲原版動畫。"]);
        t.TryAdd("Puts back the game's own animations for every character.", ["全キャラクターのアニメーションをゲーム本来のものに戻します。", "Rétablit les animations d’origine du jeu pour tous les personnages.", "Stellt für alle Charaktere die Animationen des Spiels wieder her.", "Restaura las animaciones propias del juego para todos los personajes.", "Ripristina le animazioni originali del gioco per tutti i personaggi.", "모든 캐릭터의 애니메이션을 게임 원래의 것으로 되돌립니다.", "为所有角色恢复游戏原版动画。", "為所有角色還原遊戲原版動畫。"]);
        t.TryAdd("Removes imported animations and restores the game's own.", ["読み込んだアニメーションを削除し、ゲーム本来のものに戻します。", "Supprime les animations importées et rétablit celles du jeu.", "Entfernt importierte Animationen und stellt die des Spiels wieder her.", "Quita las animaciones importadas y restaura las del juego.", "Rimuove le animazioni importate e ripristina quelle del gioco.", "가져온 애니메이션을 제거하고 게임 원래의 것을 복원합니다.", "移除导入的动画并恢复游戏原版动画。", "移除匯入的動畫並還原遊戲原版動畫。"]);
        t.TryAdd("Reimports the models of every mod with this version of the app.", ["全MODのモデルをこのバージョンのアプリで再読み込みします。", "Réimporte les modèles de tous les mods avec cette version de l’application.", "Importiert die Modelle aller Mods mit dieser Version der App neu.", "Vuelve a importar los modelos de todos los mods con esta versión de la aplicación.", "Reimporta i modelli di tutte le mod con questa versione dell'app.", "모든 모드의 모델을 이 버전의 앱으로 다시 가져옵니다.", "用本版本重新导入所有模组的模型。", "用此版本重新匯入所有模組的模型。"]);
        t.TryAdd("Picks the program or folder yourself.", ["プログラムまたはフォルダーを自分で選びます。", "Permet de choisir vous-même le programme ou le dossier.", "Lässt dich das Programm oder den Ordner selbst auswählen.", "Elige tú mismo el programa o la carpeta.", "Ti fa scegliere il programma o la cartella.", "프로그램이나 폴더를 직접 선택합니다.", "自行选择程序或文件夹。", "自行選擇程式或資料夾。"]);
        t.TryAdd("Lets the studio find it by itself.", ["スタジオに自動で探させます。", "Laisse le studio le trouver tout seul.", "Lässt das Studio es selbst finden.", "Deja que el estudio lo encuentre por sí mismo.", "Lascia che lo studio lo trovi da solo.", "스튜디오가 알아서 찾게 합니다.", "让本工具自动查找。", "讓本工作室自行尋找。"]);
        t.TryAdd("Installs your mods into the emulators once more.", ["MODをエミュレータにもう一度インストールします。", "Installe à nouveau vos mods dans les émulateurs.", "Installiert deine Mods erneut in die Emulatoren.", "Instala otra vez tus mods en los emuladores.", "Installa di nuovo le tue mod negli emulatori.", "모드를 에뮬레이터에 다시 설치합니다.", "将你的模组再次安装到模拟器中。", "將你的模組再次安裝到模擬器中。"]);
        t.TryAdd("Turns this mod off.", ["このMODをオフにします。", "Désactive ce mod.", "Schaltet diesen Mod aus.", "Desactiva este mod.", "Disattiva questa mod.", "이 모드를 끕니다.", "关闭此模组。", "關閉此模組。"]);
        t.TryAdd("Removes this message.", ["このメッセージを消します。", "Supprime ce message.", "Entfernt diese Meldung.", "Quita este mensaje.", "Rimuove questo messaggio.", "이 메시지를 지웁니다.", "移除此消息。", "移除此訊息。"]);
        t.TryAdd("Takes back your last change.", ["直前の変更を取り消します。", "Annule votre dernier changement.", "Nimmt deine letzte Änderung zurück.", "Revierte tu último cambio.", "Annulla l'ultima modifica.", "마지막 변경을 취소합니다.", "撤销你的上一步更改。", "復原你的上一步變更。"]);
        t.TryAdd("Brings back the change you undid.", ["取り消した変更を元に戻します。", "Rétablit le changement que vous avez annulé.", "Stellt die rückgängig gemachte Änderung wieder her.", "Recupera el cambio que deshiciste.", "Ripristina la modifica che hai annullato.", "취소한 변경을 되살립니다.", "恢复你撤销的更改。", "重新套用你復原的變更。"]);
        t.TryAdd("Shows the studio where the program is.", ["プログラムの場所をスタジオに指定します。", "Indique au studio où se trouve le programme.", "Zeigt dem Studio, wo das Programm liegt.", "Indica al estudio dónde está el programa.", "Indica allo studio dove si trova il programma.", "프로그램이 있는 곳을 스튜디오에 알려줍니다.", "告诉本工具该程序在哪里。", "告訴本工作室該程式在哪裡。"]);
        t.TryAdd("Opens the program's download page in your browser.", ["プログラムのダウンロードページをブラウザーで開きます。", "Ouvre la page de téléchargement du programme dans votre navigateur.", "Öffnet die Download-Seite des Programms in deinem Browser.", "Abre la página de descarga del programa en tu navegador.", "Apre nel browser la pagina di download del programma.", "프로그램의 다운로드 페이지를 브라우저에서 엽니다.", "在浏览器中打开该程序的下载页面。", "在瀏覽器中開啟該程式的下載頁面。"]);
        t.TryAdd("Puts a shortcut to the studio on your desktop.", ["スタジオのショートカットをデスクトップに作成します。", "Place un raccourci vers le studio sur votre bureau.", "Legt eine Verknüpfung zum Studio auf deinem Desktop an.", "Crea en tu escritorio un acceso directo al estudio.", "Crea sul desktop un collegamento allo studio.", "바탕 화면에 스튜디오 바로가기를 만듭니다.", "在桌面上放置本工具的快捷方式。", "在桌面建立本工作室的捷徑。"]);
        t.TryAdd("Points the desktop shortcut at this copy of the studio.", ["デスクトップのショートカットの参照先をこのコピーのスタジオにします。", "Fait pointer le raccourci du bureau vers cette copie du studio.", "Richtet die Desktop-Verknüpfung auf diese Kopie des Studios.", "Apunta el acceso directo del escritorio a esta copia del estudio.", "Fa puntare il collegamento sul desktop a questa copia dello studio.", "바탕 화면 바로가기가 이 스튜디오 사본을 가리키게 합니다.", "让桌面快捷方式指向本工具的当前副本。", "讓桌面捷徑指向目前這份本工作室程式。"]);
        t.TryAdd("Deletes temporary files the studio can make again.", ["スタジオが作り直せる一時ファイルを削除します。", "Supprime les fichiers temporaires que le studio peut recréer.", "Löscht temporäre Dateien, die das Studio neu erzeugen kann.", "Elimina los archivos temporales que el estudio puede volver a crear.", "Elimina i file temporanei che lo studio può ricreare.", "스튜디오가 다시 만들 수 있는 임시 파일을 삭제합니다.", "删除本工具可以重新生成的临时文件。", "刪除本工作室可以重新產生的暫存檔。"]);
        t.TryAdd("Looks for newer versions of the required tools.", ["必要なツールの新しいバージョンがないか調べます。", "Recherche des versions plus récentes des outils requis.", "Sucht nach neueren Versionen der benötigten Werkzeuge.", "Busca versiones más nuevas de las herramientas necesarias.", "Cerca versioni più recenti degli strumenti richiesti.", "필요한 도구의 새 버전이 있는지 찾습니다.", "查找所需工具的新版本。", "尋找必要工具的新版本。"]);
        t.TryAdd("Downloads the latest size-table data.", ["最新のサイズテーブルデータをダウンロードします。", "Télécharge les dernières données de la table des tailles.", "Lädt die neuesten Daten der Größentabelle herunter.", "Descarga los datos más recientes de la tabla de tamaños.", "Scarica i dati più recenti della tabella delle dimensioni.", "최신 크기 테이블 데이터를 내려받습니다.", "下载最新的大小表数据。", "下載最新的大小表資料。"]);
        t.TryAdd("Imports the models again with this version of the app.", ["このバージョンのアプリでモデルを読み込み直します。", "Importe à nouveau les modèles avec cette version de l’application.", "Importiert die Modelle mit dieser Version der App erneut.", "Vuelve a importar los modelos con esta versión de la aplicación.", "Importa di nuovo i modelli con questa versione dell'app.", "이 버전의 앱으로 모델을 다시 가져옵니다.", "用本版本重新导入模型。", "用此版本重新匯入模型。"]);
        t.TryAdd("Imports this model again with this version of the app.", ["このバージョンのアプリでこのモデルを読み込み直します。", "Importe à nouveau ce modèle avec cette version de l’application.", "Importiert dieses Modell mit dieser Version der App erneut.", "Vuelve a importar este modelo con esta versión de la aplicación.", "Importa di nuovo questo modello con questa versione dell'app.", "이 버전의 앱으로 이 모델을 다시 가져옵니다.", "用本版本重新导入此模型。", "用此版本重新匯入此模型。"]);
        t.TryAdd("Imports these models again with this version of the app.", ["このバージョンのアプリでこれらのモデルを読み込み直します。", "Importe à nouveau ces modèles avec cette version de l’application.", "Importiert diese Modelle mit dieser Version der App erneut.", "Vuelve a importar estos modelos con esta versión de la aplicación.", "Importa di nuovo questi modelli con questa versione dell'app.", "이 버전의 앱으로 이 모델들을 다시 가져옵니다.", "用本版本重新导入这些模型。", "用此版本重新匯入這些模型。"]);
        t.TryAdd("Picks the file yourself.", ["ファイルを自分で選びます。", "Permet de choisir vous-même le fichier.", "Lässt dich die Datei selbst auswählen.", "Elige tú mismo el archivo.", "Ti fa scegliere il file.", "파일을 직접 선택합니다.", "自行选择文件。", "自行選擇檔案。"]);
        t.TryAdd("Searches a folder for the missing files.", ["フォルダー内で足りないファイルを探します。", "Cherche les fichiers manquants dans un dossier.", "Durchsucht einen Ordner nach den fehlenden Dateien.", "Busca en una carpeta los archivos que faltan.", "Cerca in una cartella i file mancanti.", "폴더에서 누락된 파일을 찾습니다.", "在一个文件夹中查找缺失的文件。", "在資料夾中尋找遺失的檔案。"]);
        t.TryAdd("Gives every unlocked sound a random sound of the same kind.", ["ロックされていない各サウンドに、同じ種類のランダムなサウンドを割り当てます。", "Donne à chaque son non verrouillé un son aléatoire du même type.", "Gibt jedem nicht gesperrten Sound einen zufälligen Sound derselben Art.", "Da a cada sonido no bloqueado un sonido aleatorio del mismo tipo.", "Assegna a ogni suono non bloccato un suono casuale dello stesso tipo.", "잠기지 않은 모든 사운드에 같은 종류의 무작위 사운드를 지정합니다.", "为每个未锁定的声音随机分配同类声音。", "為每個未鎖定的音效隨機指定同類音效。"]);
        t.TryAdd("Puts everything that isn't locked back to the game's own.", ["ロックされていないものをすべてゲーム本来の状態に戻します。", "Rétablit les éléments d’origine du jeu pour tout ce qui n’est pas verrouillé.", "Setzt alles, was nicht gesperrt ist, auf den Stand des Spiels zurück.", "Devuelve al original del juego todo lo que no esté bloqueado.", "Riporta all'originale del gioco tutto ciò che non è bloccato.", "잠기지 않은 모든 것을 게임 원래대로 되돌립니다.", "将所有未锁定的内容恢复为游戏原版。", "將所有未鎖定的內容還原為遊戲原版。"]);
        t.TryAdd("Protects every sound from Shuffle and Reset.", ["すべてのサウンドをシャッフルとリセットから保護します。", "Protège tous les sons contre Mélanger et Réinit.", "Schützt alle Sounds vor Mischen und Reset.", "Protege todos los sonidos de Aleatorio y Restablecer.", "Protegge tutti i suoni da Casuale e Ripristina.", "모든 사운드를 섞기와 초기화로부터 보호합니다.", "保护所有声音，使其不受“打乱”和“重置”影响。", "保護所有音效，使其不受「打亂」和「重設」影響。"]);
        t.TryAdd("Lets Shuffle and Reset change every sound again.", ["すべてのサウンドを再びシャッフルとリセットの対象にします。", "Permet à Mélanger et Réinit. de modifier à nouveau tous les sons.", "Erlaubt Mischen und Reset, wieder jeden Sound zu ändern.", "Permite que Aleatorio y Restablecer vuelvan a cambiar todos los sonidos.", "Consente a Casuale e Ripristina di modificare di nuovo tutti i suoni.", "섞기와 초기화가 다시 모든 사운드를 바꿀 수 있게 합니다.", "让“打乱”和“重置”可以再次更改所有声音。", "讓「打亂」和「重設」可以再次變更所有音效。"]);
        t.TryAdd("Uses your own sound file for the selected sound.", ["選択したサウンドに自分のサウンドファイルを使います。", "Utilise votre propre fichier audio pour le son sélectionné.", "Verwendet deine eigene Audiodatei für den ausgewählten Sound.", "Usa tu propio archivo de sonido para el sonido seleccionado.", "Usa un tuo file audio per il suono selezionato.", "선택한 사운드에 직접 만든 사운드 파일을 사용합니다.", "为所选声音使用你自己的声音文件。", "為所選音效使用你自己的音效檔。"]);
        t.TryAdd("Saves the game's own sound as a .wav file.", ["ゲーム本来のサウンドを.wavファイルとして保存します。", "Enregistre le son d’origine du jeu en fichier .wav.", "Speichert den Originalsound des Spiels als .wav-Datei.", "Guarda el sonido original del juego como archivo .wav.", "Salva il suono originale del gioco come file .wav.", "게임 원래 사운드를 .wav 파일로 저장합니다.", "将游戏原版声音保存为 .wav 文件。", "將遊戲原版音效儲存為 .wav 檔案。"]);
        t.TryAdd("Saves every listed sound as .wav files.", ["一覧のすべてのサウンドを.wavファイルとして保存します。", "Enregistre tous les sons listés en fichiers .wav.", "Speichert alle aufgelisteten Sounds als .wav-Dateien.", "Guarda todos los sonidos de la lista como archivos .wav.", "Salva tutti i suoni dell'elenco come file .wav.", "목록의 모든 사운드를 .wav 파일로 저장합니다.", "将列出的所有声音保存为 .wav 文件。", "將列出的所有音效儲存為 .wav 檔案。"]);
        t.TryAdd("Keeps these choices in the working mod.", ["これらの選択を作業中のMODに保存します。", "Conserve ces choix dans le mod de travail.", "Behält diese Auswahl im Arbeits-Mod.", "Conserva estas elecciones en el mod de trabajo.", "Conserva queste scelte nella mod in lavorazione.", "이 선택 사항을 작업 중인 모드에 저장합니다.", "将这些选择保存到当前工作模组中。", "將這些選擇保存在作業中的模組中。"]);
        t.TryAdd("Puts this back to how it was.", ["これを元の状態に戻します。", "Remet cet élément dans son état précédent.", "Setzt dies auf den vorherigen Stand zurück.", "Devuelve esto a como estaba.", "Riporta questo com'era prima.", "이것을 원래 상태로 되돌립니다.", "将其恢复原状。", "將其還原成原本的樣子。"]);
        t.TryAdd("Places the equipment to fit this body.", ["装備をこの体に合わせて配置します。", "Place l’équipement pour l’adapter à ce corps.", "Platziert die Ausrüstung passend zu diesem Körper.", "Coloca el equipo para que se ajuste a este cuerpo.", "Posiziona l'equipaggiamento per adattarlo a questo corpo.", "장비를 이 몸에 맞게 배치합니다.", "放置装备使其适合此身体。", "放置裝備使其符合此身體。"]);
        t.TryAdd("Saves your changes into the mod.", ["変更をMODに保存します。", "Enregistre vos changements dans le mod.", "Speichert deine Änderungen im Mod.", "Guarda tus cambios en el mod.", "Salva le tue modifiche nella mod.", "변경 사항을 모드에 저장합니다.", "将你的更改保存到模组中。", "將你的變更儲存到模組中。"]);
        t.TryAdd("Shows more sliders.", ["スライダーをさらに表示します。", "Affiche plus de curseurs.", "Zeigt mehr Schieberegler.", "Muestra más controles deslizantes.", "Mostra più cursori.", "더 많은 슬라이더를 보여줍니다.", "显示更多滑块。", "顯示更多滑桿。"]);
        t.TryAdd("Shows fewer sliders.", ["表示するスライダーを減らします。", "Affiche moins de curseurs.", "Zeigt weniger Schieberegler.", "Muestra menos controles deslizantes.", "Mostra meno cursori.", "슬라이더를 적게 보여줍니다.", "显示较少的滑块。", "顯示較少滑桿。"]);
        t.TryAdd("Puts the selected part back to the game's colour.", ["選択した部位をゲームの色に戻します。", "Rétablit la couleur du jeu pour la partie sélectionnée.", "Setzt das ausgewählte Teil auf die Farbe des Spiels zurück.", "Devuelve la parte seleccionada al color del juego.", "Riporta la parte selezionata al colore del gioco.", "선택한 부위를 게임의 색으로 되돌립니다.", "将所选部件恢复为游戏原版颜色。", "將所選部件還原為遊戲原版顏色。"]);
        t.TryAdd("Sizes the equipment to this character.", ["装備をこのキャラクターのサイズに合わせます。", "Adapte la taille de l’équipement à ce personnage.", "Passt die Größe der Ausrüstung an diesen Charakter an.", "Ajusta el tamaño del equipo a este personaje.", "Adatta le dimensioni dell'equipaggiamento a questo personaggio.", "장비 크기를 이 캐릭터에 맞춥니다.", "按此角色调整装备大小。", "依此角色調整裝備大小。"]);
        t.TryAdd("Restores joints to where they were.", ["関節を元の位置に戻します。", "Remet les articulations à leur position précédente.", "Setzt die Gelenke an ihre vorherige Position zurück.", "Devuelve las articulaciones a donde estaban.", "Riporta le articolazioni dove si trovavano.", "관절을 원래 위치로 되돌립니다.", "将关节恢复到原来的位置。", "將關節還原到原本的位置。"]);
        t.TryAdd("Previews the skeleton in a test pose.", ["テストポーズで骨格をプレビューします。", "Prévisualise le squelette dans une pose de test.", "Zeigt das Skelett in einer Testpose.", "Muestra el esqueleto en una pose de prueba.", "Mostra lo scheletro in una posa di prova.", "테스트 포즈로 뼈대를 미리 봅니다.", "以测试姿势预览骨架。", "以測試姿勢預覽骨架。"]);
        t.TryAdd("Saves the joint changes into the mod.", ["関節の変更をMODに保存します。", "Enregistre les changements d’articulations dans le mod.", "Speichert die Gelenkänderungen im Mod.", "Guarda en el mod los cambios de las articulaciones.", "Salva nella mod le modifiche alle articolazioni.", "관절 변경 사항을 모드에 저장합니다.", "将关节更改保存到模组中。", "將關節變更儲存到模組中。"]);
        t.TryAdd("Uses a model from your own 3D file.", ["自分の3Dファイルのモデルを使います。", "Utilise un modèle issu de votre propre fichier 3D.", "Verwendet ein Modell aus deiner eigenen 3D-Datei.", "Usa un modelo de tu propio archivo 3D.", "Usa un modello da un tuo file 3D.", "직접 가진 3D 파일의 모델을 사용합니다.", "使用你自己的 3D 文件中的模型。", "使用你自己的 3D 檔案中的模型。"]);
        t.TryAdd("Gives each unlocked action on this tab a random clip.", ["このタブのロックされていない各アクションにランダムなクリップを割り当てます。", "Donne à chaque action non verrouillée de cet onglet un clip aléatoire.", "Gibt jeder nicht gesperrten Aktion in diesem Tab einen zufälligen Clip.", "Da a cada acción no bloqueada de esta pestaña un clip aleatorio.", "Assegna una clip casuale a ogni azione non bloccata di questa scheda.", "이 탭의 잠기지 않은 각 동작에 무작위 클립을 지정합니다.", "为此标签页上每个未锁定的动作随机分配动画片段。", "為此分頁上每個未鎖定的動作隨機指定動畫片段。"]);
        t.TryAdd("Keeps this tab's actions from being shuffled.", ["このタブのアクションがシャッフルされないようにします。", "Empêche le mélange des actions de cet onglet.", "Verhindert, dass die Aktionen dieses Tabs gemischt werden.", "Impide que las acciones de esta pestaña se mezclen.", "Impedisce che le azioni di questa scheda vengano mescolate.", "이 탭의 동작이 섞이지 않게 합니다.", "使此标签页的动作不被打乱。", "讓此分頁的動作不會被打亂。"]);
        t.TryAdd("Lets Shuffle change this tab's actions again.", ["このタブのアクションを再びシャッフルで変更できるようにします。", "Permet à Mélanger de modifier à nouveau les actions de cet onglet.", "Erlaubt Mischen, die Aktionen dieses Tabs wieder zu ändern.", "Permite que Aleatorio vuelva a cambiar las acciones de esta pestaña.", "Consente a Casuale di modificare di nuovo le azioni di questa scheda.", "섞기가 다시 이 탭의 동작을 바꿀 수 있게 합니다.", "让“打乱”可以再次更改此标签页的动作。", "讓「打亂」可以再次變更此分頁的動作。"]);
        t.TryAdd("Picks this game model.", ["このゲーム内モデルを選びます。", "Choisit ce modèle du jeu.", "Wählt dieses Spielmodell aus.", "Elige este modelo del juego.", "Sceglie questo modello del gioco.", "이 게임 모델을 선택합니다.", "选用此游戏模型。", "選用此遊戲模型。"]);
        t.TryAdd("Points this out in the preview.", ["プレビューでこれを示します。", "Montre ceci dans l’aperçu.", "Hebt dies in der Vorschau hervor.", "Señala esto en la vista previa.", "Lo indica nell'anteprima.", "미리보기에서 이것을 가리켜 보여줍니다.", "在预览中指出此处。", "在預覽中指出此處。"]);
        t.TryAdd("Tries to fix this problem automatically.", ["この問題の自動修正を試みます。", "Tente de corriger ce problème automatiquement.", "Versucht, dieses Problem automatisch zu beheben.", "Intenta solucionar este problema automáticamente.", "Tenta di risolvere automaticamente questo problema.", "이 문제를 자동으로 고쳐 봅니다.", "尝试自动修复此问题。", "嘗試自動修正此問題。"]);
        t.TryAdd("Fixes every problem that can be fixed automatically.", ["自動で修正できる問題をすべて修正します。", "Corrige tous les problèmes qui peuvent l’être automatiquement.", "Behebt alle Probleme, die sich automatisch beheben lassen.", "Corrige todos los problemas que se pueden solucionar automáticamente.", "Risolve tutti i problemi che possono essere corretti automaticamente.", "자동으로 고칠 수 있는 모든 문제를 수정합니다.", "修复所有可以自动修复的问题。", "修正所有可自動修正的問題。"]);
        t.TryAdd("Lists every finding.", ["すべての検出結果を一覧表示します。", "Liste tous les problèmes détectés.", "Listet alle Befunde auf.", "Enumera todos los hallazgos.", "Elenca tutte le segnalazioni.", "모든 발견 항목을 나열합니다.", "列出所有问题。", "列出所有問題。"]);
        t.TryAdd("Moves the clipping part inward so it stays inside the clothes.", ["はみ出しているパーツを内側に移動し、服の中に収めます。", "Déplace la partie qui dépasse vers l’intérieur pour qu’elle reste sous les vêtements.", "Schiebt das durchstoßende Teil nach innen, damit es unter der Kleidung bleibt.", "Mueve hacia dentro la parte que atraviesa para que quede dentro de la ropa.", "Sposta verso l'interno la parte che compenetra, così resta dentro i vestiti.", "옷을 뚫고 나온 부위를 안쪽으로 옮겨 옷 속에 있게 합니다.", "将穿模部分向内移动，使其保持在衣服里面。", "將穿模的部分向內移，使其保持在衣服裡面。"]);
        t.TryAdd("Stops the preview animation.", ["プレビューのアニメーションを止めます。", "Arrête l’animation de l’aperçu.", "Hält die Vorschauanimation an.", "Detiene la animación de la vista previa.", "Ferma l'animazione dell'anteprima.", "미리보기 애니메이션을 멈춥니다.", "停止预览动画。", "停止預覽動畫。"]);
        t.TryAdd("Starts the preview animation.", ["プレビューのアニメーションを再生します。", "Lance l’animation de l’aperçu.", "Startet die Vorschauanimation.", "Inicia la animación de la vista previa.", "Avvia l'animazione dell'anteprima.", "미리보기 애니메이션을 재생합니다.", "开始播放预览动画。", "開始播放預覽動畫。"]);
        t.TryAdd("Stays in this window to make more changes.", ["このウィンドウにとどまって編集を続けます。", "Reste dans cette fenêtre pour faire d’autres changements.", "Bleibt in diesem Fenster, damit du weitere Änderungen vornehmen kannst.", "Permanece en esta ventana para hacer más cambios.", "Resta in questa finestra per fare altre modifiche.", "이 창에 남아 편집을 계속합니다.", "留在此窗口继续修改。", "留在此視窗繼續修改。"]);
        t.TryAdd("Shows your model in the preview again.", ["プレビューに自分のモデルを再び表示します。", "Affiche à nouveau votre modèle dans l’aperçu.", "Zeigt wieder dein Modell in der Vorschau.", "Vuelve a mostrar tu modelo en la vista previa.", "Mostra di nuovo il tuo modello nell'anteprima.", "미리보기에 내 모델을 다시 보여줍니다.", "在预览中重新显示你的模型。", "在預覽中重新顯示你的模型。"]);
        t.TryAdd("Shows the game's own model, to compare.", ["比較のためにゲーム本来のモデルを表示します。", "Affiche le modèle d’origine du jeu, pour comparer.", "Zeigt zum Vergleich das Originalmodell des Spiels.", "Muestra el modelo original del juego para comparar.", "Mostra il modello originale del gioco per il confronto.", "비교할 수 있도록 게임 원래 모델을 보여줍니다.", "显示游戏原版模型以作比较。", "顯示遊戲原版模型以供比較。"]);
        t.TryAdd("Picks the suggested character.", ["提案されたキャラクターを選びます。", "Choisit le personnage suggéré.", "Wählt den vorgeschlagenen Charakter.", "Elige el personaje sugerido.", "Sceglie il personaggio suggerito.", "제안된 캐릭터를 선택합니다.", "选择建议的角色。", "選擇建議的角色。"]);
        t.TryAdd("Lets the studio choose this material again.", ["このマテリアルを再びスタジオに自動で選ばせます。", "Laisse de nouveau le studio choisir ce matériau.", "Lässt das Studio dieses Material wieder selbst wählen.", "Deja que el estudio vuelva a elegir este material.", "Lascia che lo studio scelga di nuovo questo materiale.", "이 재질을 스튜디오가 다시 자동으로 고르게 합니다.", "让本工具重新自动选择此材质。", "讓本工作室重新自動選擇此材質。"]);
        t.TryAdd("Runs the step once more.", ["この手順をもう一度実行します。", "Exécute l’étape une nouvelle fois.", "Führt den Schritt noch einmal aus.", "Ejecuta el paso una vez más.", "Esegue di nuovo il passaggio.", "이 단계를 한 번 더 실행합니다.", "再次执行此步骤。", "再次執行此步驟。"]);
        t.TryAdd("Picks a different file.", ["別のファイルを選びます。", "Permet de choisir un autre fichier.", "Wählt eine andere Datei aus.", "Elige un archivo distinto.", "Sceglie un altro file.", "다른 파일을 선택합니다.", "另选一个文件。", "另選一個檔案。"]);
        t.TryAdd("Writes the model into the mod named in the tile.", ["タイルに表示されたMODにモデルを書き込みます。", "Écrit le modèle dans le mod indiqué sur la tuile.", "Schreibt das Modell in den Mod, der auf der Kachel genannt ist.", "Escribe el modelo en el mod indicado en el recuadro.", "Scrive il modello nella mod indicata nel riquadro.", "타일에 적힌 모드에 모델을 기록합니다.", "将模型写入卡片上标明的模组。", "將模型寫入卡片上標示的模組。"]);
        t.TryAdd("Brings the chosen files into the studio.", ["選んだファイルをスタジオに取り込みます。", "Importe les fichiers choisis dans le studio.", "Holt die gewählten Dateien ins Studio.", "Trae al estudio los archivos elegidos.", "Porta nello studio i file scelti.", "선택한 파일을 스튜디오로 가져옵니다.", "将所选文件导入本工具。", "將所選檔案匯入本工作室。"]);
        t.TryAdd("Opens the Mods tab.", ["MODタブを開きます。", "Ouvre l’onglet Mods.", "Öffnet den Tab „Mods“.", "Abre la pestaña Mods.", "Apre la scheda Mod.", "모드 탭을 엽니다.", "打开“模组”标签页。", "開啟「模組」分頁。"]);
        t.TryAdd("Opens the Workshop.", ["ワークショップを開きます。", "Ouvre l’Atelier.", "Öffnet den Workshop.", "Abre el Taller.", "Apre l'Officina.", "작업실을 엽니다.", "打开工作区。", "開啟工作室。"]);
        t.TryAdd("Changes back to that game.", ["そのゲームに戻します。", "Revient à ce jeu.", "Wechselt zurück zu diesem Spiel.", "Vuelve a ese juego.", "Torna a quel gioco.", "해당 게임으로 다시 바꿉니다.", "切换回那个游戏。", "切換回該遊戲。"]);
        t.TryAdd("Makes the mod from your changes.", ["変更内容からMODを作成します。", "Crée le mod à partir de vos changements.", "Erstellt den Mod aus deinen Änderungen.", "Crea el mod a partir de tus cambios.", "Crea la mod dalle tue modifiche.", "변경 사항으로 모드를 만듭니다.", "根据你的更改生成模组。", "依你的變更製作模組。"]);
        t.TryAdd("Adds a folder where mods are installed.", ["MODをインストールするフォルダーを追加します。", "Ajoute un dossier où les mods sont installés.", "Fügt einen Ordner hinzu, in den Mods installiert werden.", "Añade una carpeta donde se instalan los mods.", "Aggiunge una cartella in cui vengono installate le mod.", "모드를 설치할 폴더를 추가합니다.", "添加一个用于安装模组的文件夹。", "新增一個用來安裝模組的資料夾。"]);
        t.TryAdd("Looks for installed emulators and game folders.", ["インストール済みのエミュレータとゲームフォルダーを探します。", "Recherche les émulateurs et les dossiers de jeu installés.", "Sucht nach installierten Emulatoren und Spielordnern.", "Busca emuladores y carpetas de juego instalados.", "Cerca gli emulatori e le cartelle di gioco installati.", "설치된 에뮬레이터와 게임 폴더를 찾습니다.", "查找已安装的模拟器和游戏文件夹。", "尋找已安裝的模擬器和遊戲資料夾。"]);
        t.TryAdd("Copies the mod into the game's folder.", ["MODをゲームのフォルダーにコピーします。", "Copie le mod dans le dossier du jeu.", "Kopiert den Mod in den Ordner des Spiels.", "Copia el mod en la carpeta del juego.", "Copia la mod nella cartella del gioco.", "모드를 게임 폴더에 복사합니다.", "将模组复制到游戏的文件夹中。", "將模組複製到遊戲的資料夾中。"]);
        t.TryAdd("Opens the mod's folder.", ["MODのフォルダーを開きます。", "Ouvre le dossier du mod.", "Öffnet den Ordner des Mods.", "Abre la carpeta del mod.", "Apre la cartella della mod.", "모드 폴더를 엽니다.", "打开模组的文件夹。", "開啟模組的資料夾。"]);
        t.TryAdd("Opens a 3DS game archive or model.", ["3DS版のゲームアーカイブまたはモデルを開きます。", "Ouvre une archive ou un modèle d’un jeu 3DS.", "Öffnet ein 3DS-Spielarchiv oder -Modell.", "Abre un archivo comprimido o un modelo de un juego de 3DS.", "Apre un archivio o un modello di un gioco per 3DS.", "3DS 게임 아카이브나 모델을 엽니다.", "打开 3DS 游戏压缩包或模型。", "開啟 3DS 遊戲封存檔或模型。"]);
        t.TryAdd("Puts your PNG picture in place of the selected texture.", ["選択したテクスチャを自分のPNG画像に置き換えます。", "Met votre image PNG à la place de la texture sélectionnée.", "Setzt dein PNG-Bild an die Stelle der ausgewählten Textur.", "Pone tu imagen PNG en lugar de la textura seleccionada.", "Mette la tua immagine PNG al posto della texture selezionata.", "선택한 텍스처를 내 PNG 그림으로 바꿉니다.", "用你的 PNG 图片替换所选纹理。", "用你的 PNG 圖片取代所選材質貼圖。"]);
        t.TryAdd("Saves the selected texture as a picture.", ["選択したテクスチャを画像として保存します。", "Enregistre la texture sélectionnée en image.", "Speichert die ausgewählte Textur als Bild.", "Guarda la textura seleccionada como imagen.", "Salva la texture selezionata come immagine.", "선택한 텍스처를 그림 파일로 저장합니다.", "将所选纹理保存为图片。", "將所選材質貼圖儲存為圖片。"]);
        t.TryAdd("Puts the edited file into your mod library.", ["編集したファイルをMODライブラリに追加します。", "Place le fichier modifié dans votre bibliothèque de mods.", "Legt die bearbeitete Datei in deiner Mod-Bibliothek ab.", "Mete el archivo editado en tu biblioteca de mods.", "Inserisce il file modificato nella libreria di mod.", "편집한 파일을 모드 라이브러리에 넣습니다.", "将编辑过的文件放入你的模组库。", "將編輯過的檔案放入你的模組庫。"]);
        t.TryAdd("Adds this step to the schedule.", ["この手順をスケジュールに追加します。", "Ajoute cette étape à l’emploi du temps.", "Fügt diesen Schritt zum Zeitplan hinzu.", "Añade este paso al horario.", "Aggiunge questo passaggio al programma.", "이 단계를 일정에 추가합니다.", "将此步骤添加到日程中。", "將此步驟新增至行程。"]);
        t.TryAdd("Goes to the previous step.", ["前の手順に移動します。", "Revient à l’étape précédente.", "Geht zum vorherigen Schritt.", "Va al paso anterior.", "Va al passaggio precedente.", "이전 단계로 갑니다.", "返回上一步。", "回到上一步。"]);
        t.TryAdd("Goes to the previous view.", ["前の画面に戻ります。", "Revient à la vue précédente.", "Geht zur vorherigen Ansicht.", "Va a la vista anterior.", "Va alla vista precedente.", "이전 화면으로 갑니다.", "返回上一个视图。", "回到上一個檢視畫面。"]);
        t.TryAdd("Opens an animation file from your PC.", ["PCのアニメーションファイルを開きます。", "Ouvre un fichier d’animation de votre PC.", "Öffnet eine Animationsdatei von deinem PC.", "Abre un archivo de animación de tu PC.", "Apre un file di animazione dal tuo PC.", "PC의 애니메이션 파일을 엽니다.", "打开电脑上的动画文件。", "開啟電腦上的動畫檔案。"]);
        t.TryAdd("Takes a move from one of the game's characters.", ["ゲーム内のキャラクターから動きを取り込みます。", "Reprend un mouvement d’un des personnages du jeu.", "Übernimmt eine Bewegung von einem Charakter des Spiels.", "Toma un movimiento de uno de los personajes del juego.", "Prende un movimento da uno dei personaggi del gioco.", "게임 캐릭터 중 하나에서 동작을 가져옵니다.", "从游戏角色身上取一个动作。", "從遊戲角色身上取用一個動作。"]);
        t.TryAdd("Keeps the old animation and adds this as an extra one.", ["元のアニメーションを残し、これを追加分として加えます。", "Conserve l’ancienne animation et ajoute celle-ci en plus.", "Behält die alte Animation und fügt diese zusätzlich hinzu.", "Conserva la animación antigua y añade esta como una más.", "Conserva la vecchia animazione e aggiunge questa come ulteriore.", "기존 애니메이션을 남기고 이것을 추가로 넣습니다.", "保留旧动画，并将此动画作为额外动画添加。", "保留舊動畫，並將此動畫作為額外動畫新增。"]);
        t.TryAdd("Picks the skeleton file this animation was made for.", ["このアニメーションの元になった骨格ファイルを選びます。", "Choisit le fichier de squelette pour lequel cette animation a été faite.", "Wählt die Skelettdatei, für die diese Animation erstellt wurde.", "Elige el archivo de esqueleto para el que se hizo esta animación.", "Sceglie il file dello scheletro per cui è stata creata questa animazione.", "이 애니메이션이 만들어진 뼈대 파일을 선택합니다.", "选择此动画所对应的骨架文件。", "選擇此動畫所對應的骨架檔案。"]);
        t.TryAdd("Turns a Havok .hkx file into a format the studio can read.", ["Havokの.hkxファイルをスタジオで読める形式に変換します。", "Transforme un fichier Havok .hkx dans un format lisible par le studio.", "Wandelt eine Havok-.hkx-Datei in ein Format um, das das Studio lesen kann.", "Convierte un archivo .hkx de Havok a un formato que el estudio puede leer.", "Converte un file .hkx di Havok in un formato che lo studio può leggere.", "Havok .hkx 파일을 스튜디오가 읽을 수 있는 형식으로 바꿉니다.", "将 Havok .hkx 文件转换为本工具可读取的格式。", "將 Havok .hkx 檔案轉換為本工作室可讀取的格式。"]);
        t.TryAdd("Starts over with another animation.", ["別のアニメーションで最初からやり直します。", "Recommence avec une autre animation.", "Beginnt von vorn mit einer weiteren Animation.", "Empieza de nuevo con otra animación.", "Ricomincia con un'altra animazione.", "다른 애니메이션으로 처음부터 다시 시작합니다.", "用另一个动画重新开始。", "用另一個動畫重新開始。"]);
        t.TryAdd("Shows the files that were saved.", ["保存されたファイルを表示します。", "Affiche les fichiers qui ont été enregistrés.", "Zeigt die gespeicherten Dateien.", "Muestra los archivos que se han guardado.", "Mostra i file che sono stati salvati.", "저장된 파일을 보여줍니다.", "显示已保存的文件。", "顯示已儲存的檔案。"]);
        t.TryAdd("Jumps to this change.", ["この変更箇所に移動します。", "Saute à ce changement.", "Springt zu dieser Änderung.", "Salta a este cambio.", "Salta a questa modifica.", "이 변경 위치로 이동합니다.", "跳转到此更改。", "跳至此變更。"]);
        t.TryAdd("Writes a new line of dialogue.", ["新しい台詞を書きます。", "Écrit une nouvelle réplique de dialogue.", "Schreibt eine neue Dialogzeile.", "Escribe una nueva línea de diálogo.", "Scrive una nuova battuta di dialogo.", "새 대사 줄을 작성합니다.", "编写一句新台词。", "撰寫一句新台詞。"]);
        t.TryAdd("Shows the game's text codes.", ["ゲームのテキストコードを表示します。", "Affiche les codes de texte du jeu.", "Zeigt die Textcodes des Spiels.", "Muestra los códigos de texto del juego.", "Mostra i codici di testo del gioco.", "게임의 텍스트 코드를 보여줍니다.", "显示游戏的文本代码。", "顯示遊戲的文字代碼。"]);
        t.TryAdd("Hides the game's text codes.", ["ゲームのテキストコードを非表示にします。", "Masque les codes de texte du jeu.", "Blendet die Textcodes des Spiels aus.", "Oculta los códigos de texto del juego.", "Nasconde i codici di testo del gioco.", "게임의 텍스트 코드를 숨깁니다.", "隐藏游戏的文本代码。", "隱藏遊戲的文字代碼。"]);
        t.TryAdd("Puts this line back to how it was.", ["この行を元の状態に戻します。", "Remet cette réplique dans son état précédent.", "Setzt diese Zeile auf den vorherigen Stand zurück.", "Devuelve esta línea a como estaba.", "Riporta questa battuta com'era prima.", "이 줄을 원래대로 되돌립니다.", "将这句台词恢复原状。", "將這句台詞還原成原本的樣子。"]);
        t.TryAdd("Rewraps the line so it fits the game's text box.", ["ゲームのテキストボックスに収まるように行を折り返し直します。", "Réorganise la réplique pour qu’elle tienne dans la boîte de dialogue du jeu.", "Bricht die Zeile neu um, damit sie in die Textbox des Spiels passt.", "Reajusta los saltos de línea para que quepa en el cuadro de texto del juego.", "Ridistribuisce le righe della battuta per farla stare nel riquadro del gioco.", "줄이 게임의 글상자에 맞도록 줄바꿈을 다시 합니다.", "重新换行，使台词适合游戏的文本框。", "重新換行，使台詞符合遊戲的文字框。"]);
        t.TryAdd("Shows the line before this one.", ["前の行を表示します。", "Affiche la réplique avant celle-ci.", "Zeigt die Zeile davor.", "Muestra la línea anterior a esta.", "Mostra la battuta precedente a questa.", "이전 줄을 보여줍니다.", "显示此句之前的台词。", "顯示這句之前的台詞。"]);
        t.TryAdd("Shows the line after this one.", ["次の行を表示します。", "Affiche la réplique après celle-ci.", "Zeigt die Zeile danach.", "Muestra la línea siguiente a esta.", "Mostra la battuta successiva a questa.", "다음 줄을 보여줍니다.", "显示此句之后的台词。", "顯示這句之後的台詞。"]);
        t.TryAdd("Adds the new line.", ["新しい行を追加します。", "Ajoute la nouvelle réplique.", "Fügt die neue Zeile hinzu.", "Añade la nueva línea.", "Aggiunge la nuova battuta.", "새 줄을 추가합니다.", "添加这句新台词。", "新增這句新台詞。"]);
        t.TryAdd("Chooses which list the character appears under.", ["キャラクターを表示する一覧を選びます。", "Choisit la liste sous laquelle le personnage apparaît.", "Legt fest, unter welcher Liste der Charakter erscheint.", "Elige en qué lista aparece el personaje.", "Sceglie in quale elenco compare il personaggio.", "캐릭터가 표시될 목록을 선택합니다.", "选择角色显示在哪个列表下。", "選擇角色要列在哪個清單下。"]);
        t.TryAdd("Trades daily schedules with another character.", ["別のキャラクターと1日のスケジュールを交換します。", "Échange les emplois du temps avec un autre personnage.", "Tauscht den Tagesablauf mit einem anderen Charakter.", "Intercambia los horarios diarios con otro personaje.", "Scambia i programmi giornalieri con un altro personaggio.", "다른 캐릭터와 하루 일정을 맞바꿉니다.", "与另一个角色交换每日日程。", "與另一個角色交換每日行程。"]);
        t.TryAdd("Keeps this day visible underneath while you open another.", ["別の日を開いている間も、この日を下に表示し続けます。", "Garde ce jour visible en dessous pendant que vous en ouvrez un autre.", "Hält diesen Tag unten sichtbar, während du einen anderen öffnest.", "Mantiene este día visible debajo mientras abres otro.", "Tiene visibile sotto questo giorno mentre ne apri un altro.", "다른 날을 열어도 이 날을 아래에 계속 표시합니다.", "打开另一天时，让这一天继续显示在下方。", "開啟另一天時，讓這一天繼續顯示在下方。"]);
        t.TryAdd("Removes the pinned day.", ["固定した日を外します。", "Retire le jour épinglé.", "Entfernt den angehefteten Tag.", "Quita el día fijado.", "Rimuove il giorno fissato.", "고정한 날을 없앱니다.", "移除固定的日期。", "移除釘選的日期。"]);
        t.TryAdd("Shows where the character stands during the day.", ["キャラクターが1日の中でどこに立つかを表示します。", "Montre où se tient le personnage pendant la journée.", "Zeigt, wo der Charakter im Laufe des Tages steht.", "Muestra dónde está el personaje durante el día.", "Mostra dove si trova il personaggio durante il giorno.", "하루 동안 캐릭터가 서 있는 곳을 보여줍니다.", "显示角色一天中所在的位置。", "顯示角色一天中所在的位置。"]);
        t.TryAdd("Zooms out to show the whole day.", ["縮小して1日全体を表示します。", "Dézoome pour afficher la journée entière.", "Zoomt heraus, um den ganzen Tag zu zeigen.", "Aleja la vista para mostrar el día completo.", "Riduce lo zoom per mostrare l'intera giornata.", "축소하여 하루 전체를 보여줍니다.", "缩小视图以显示全天。", "縮小檢視以顯示全天。"]);
        t.TryAdd("Applies this change to the step.", ["この変更を手順に適用します。", "Applique ce changement à l’étape.", "Wendet diese Änderung auf den Schritt an.", "Aplica este cambio al paso.", "Applica questa modifica al passaggio.", "이 변경을 단계에 적용합니다.", "将此更改应用到该步骤。", "將此變更套用到該步驟。"]);
        t.TryAdd("Saves a copy of this piece to use later.", ["後で使えるようにこのパーツのコピーを保存します。", "Enregistre une copie de cet élément pour l’utiliser plus tard.", "Speichert eine Kopie dieses Bausteins zur späteren Verwendung.", "Guarda una copia de esta pieza para usarla más tarde.", "Salva una copia di questo pezzo da usare in seguito.", "나중에 쓸 수 있도록 이 조각의 사본을 저장합니다.", "保存此部件的副本以备后用。", "儲存此片段的副本以供日後使用。"]);
        t.TryAdd("Takes this piece out of the schedule.", ["このパーツをスケジュールから取り除きます。", "Retire cet élément de l’emploi du temps.", "Nimmt diesen Baustein aus dem Zeitplan.", "Quita esta pieza del horario.", "Toglie questo pezzo dal programma.", "이 조각을 일정에서 뺍니다.", "从日程中取出此部件。", "將此片段從行程中取出。"]);
        t.TryAdd("Shows the day as a written list.", ["1日の内容を文章の一覧で表示します。", "Affiche la journée sous forme de liste écrite.", "Zeigt den Tag als geschriebene Liste.", "Muestra el día como una lista escrita.", "Mostra la giornata come elenco scritto.", "하루 일정을 글 목록으로 보여줍니다.", "以文字列表显示这一天。", "以文字清單顯示這一天。"]);
        t.TryAdd("Shows the day as a timeline again.", ["1日の内容を再びタイムラインで表示します。", "Affiche à nouveau la journée sous forme de frise chronologique.", "Zeigt den Tag wieder als Zeitleiste.", "Vuelve a mostrar el día como una cronología.", "Mostra di nuovo la giornata come cronologia.", "하루 일정을 다시 타임라인으로 보여줍니다.", "重新以时间轴显示这一天。", "重新以時間軸顯示這一天。"]);
        t.TryAdd("Plays this at the time marked on the timeline.", ["タイムラインで示した時刻にこれを再生します。", "Joue ceci à l’heure marquée sur la frise chronologique.", "Spielt dies zu der auf der Zeitleiste markierten Zeit ab.", "Reproduce esto en el momento marcado en la cronología.", "Lo riproduce nel momento indicato sulla cronologia.", "타임라인에 표시한 시각에 이것을 재생합니다.", "在时间轴上标记的时间播放此内容。", "在時間軸上標記的時間播放此內容。"]);
        t.TryAdd("Creates a new schedule piece.", ["新しいスケジュールのパーツを作成します。", "Crée un nouvel élément d’emploi du temps.", "Erstellt einen neuen Zeitplan-Baustein.", "Crea una nueva pieza de horario.", "Crea un nuovo pezzo di programma.", "새 일정 조각을 만듭니다.", "创建一个新的日程部件。", "建立一個新的行程片段。"]);
        t.TryAdd("Opens the pieces you have kept.", ["保管したパーツを開きます。", "Ouvre les éléments que vous avez gardés.", "Öffnet die Bausteine, die du aufbewahrt hast.", "Abre las piezas que has guardado.", "Apre i pezzi che hai conservato.", "보관해 둔 조각을 엽니다.", "打开你存放的部件。", "開啟你存放的片段。"]);
        t.TryAdd("Closes the drawer.", ["引き出しを閉じます。", "Ferme le tiroir.", "Schließt die Schublade.", "Cierra el panel lateral.", "Chiude il pannello laterale.", "서랍을 닫습니다.", "关闭抽屉栏。", "關閉側邊欄。"]);
        t.TryAdd("Opens the drawer.", ["引き出しを開きます。", "Ouvre le tiroir.", "Öffnet die Schublade.", "Abre el panel lateral.", "Apre il pannello laterale.", "서랍을 엽니다.", "打开抽屉栏。", "開啟側邊欄。"]);
        t.TryAdd("Picks what the character does in this step.", ["この手順でキャラクターが何をするかを選びます。", "Choisit ce que fait le personnage à cette étape.", "Legt fest, was der Charakter in diesem Schritt tut.", "Elige lo que hace el personaje en este paso.", "Sceglie cosa fa il personaggio in questo passaggio.", "이 단계에서 캐릭터가 할 행동을 선택합니다.", "选择角色在此步骤中做什么。", "選擇角色在此步驟中做什麼。"]);
        t.TryAdd("Moves where the character stands.", ["キャラクターが立つ場所を移動します。", "Déplace l’endroit où se tient le personnage.", "Verschiebt die Stelle, an der der Charakter steht.", "Cambia el sitio donde está el personaje.", "Sposta il punto in cui si trova il personaggio.", "캐릭터가 서 있는 위치를 옮깁니다.", "移动角色的站立位置。", "移動角色的站立位置。"]);
        t.TryAdd("Shows what is said at this place.", ["この場所で話される台詞を表示します。", "Affiche ce qui est dit à cet endroit.", "Zeigt, was an diesem Ort gesagt wird.", "Muestra lo que se dice en este lugar.", "Mostra cosa viene detto in questo luogo.", "이 장소에서 하는 말을 보여줍니다.", "显示在此地点说的话。", "顯示在此地點說的話。"]);
        t.TryAdd("Adds a line said at this place.", ["この場所で話される台詞を追加します。", "Ajoute une réplique dite à cet endroit.", "Fügt eine Zeile hinzu, die an diesem Ort gesagt wird.", "Añade una línea que se dice en este lugar.", "Aggiunge una battuta detta in questo luogo.", "이 장소에서 할 대사를 추가합니다.", "添加一句在此地点说的台词。", "新增一句在此地點說的台詞。"]);
        t.TryAdd("Deletes this standing place.", ["この立ち位置を削除します。", "Supprime cet emplacement.", "Löscht diesen Standort.", "Elimina este lugar de permanencia.", "Elimina questo punto di sosta.", "이 서 있는 장소를 삭제합니다.", "删除这个站立点。", "刪除這個站立點。"]);
        t.TryAdd("Makes the character always stand here.", ["キャラクターがいつもここに立つようにします。", "Fait en sorte que le personnage se tienne toujours ici.", "Lässt den Charakter immer hier stehen.", "Hace que el personaje esté siempre aquí.", "Fa stare il personaggio sempre qui.", "캐릭터가 항상 여기에 서게 합니다.", "让角色始终站在这里。", "讓角色一律站在這裡。"]);
        t.TryAdd("Moves it to the chosen spot.", ["選んだ地点に移動します。", "Le déplace à l’endroit choisi.", "Verschiebt es an die gewählte Stelle.", "Lo mueve al punto elegido.", "Lo sposta nel punto scelto.", "선택한 지점으로 옮깁니다.", "将其移到所选位置。", "將其移到所選位置。"]);
        t.TryAdd("Writes the edited dialogue into the mod.", ["編集した台詞をMODに書き込みます。", "Écrit le dialogue modifié dans le mod.", "Schreibt den bearbeiteten Dialog in den Mod.", "Escribe en el mod el diálogo editado.", "Scrive nella mod il dialogo modificato.", "편집한 대사를 모드에 기록합니다.", "将编辑过的对话写入模组。", "將編輯過的對話寫入模組。"]);
        t.TryAdd("Replaces this match.", ["この一致箇所を置き換えます。", "Remplace cette occurrence.", "Ersetzt diesen Treffer.", "Reemplaza esta coincidencia.", "Sostituisce questa corrispondenza.", "이 일치 항목을 바꿉니다.", "替换此匹配项。", "取代此相符項目。"]);
        t.TryAdd("Replaces every ticked match.", ["チェックしたすべての一致箇所を置き換えます。", "Remplace toutes les occurrences cochées.", "Ersetzt alle angehakten Treffer.", "Reemplaza todas las coincidencias marcadas.", "Sostituisce tutte le corrispondenze spuntate.", "체크한 모든 일치 항목을 바꿉니다.", "替换所有勾选的匹配项。", "取代所有勾選的相符項目。"]);
        t.TryAdd("Deletes the match from every ticked line.", ["チェックしたすべての行から一致部分を削除します。", "Supprime l’occurrence de toutes les répliques cochées.", "Löscht den Treffer aus allen angehakten Zeilen.", "Borra la coincidencia de todas las líneas marcadas.", "Elimina la corrispondenza da tutte le battute spuntate.", "체크한 모든 줄에서 일치하는 부분을 삭제합니다.", "从所有勾选的台词中删除匹配内容。", "從所有勾選的台詞中刪除相符內容。"]);
        t.TryAdd("Returns to the character list.", ["キャラクター一覧に戻ります。", "Revient à la liste des personnages.", "Kehrt zur Charakterliste zurück.", "Vuelve a la lista de personajes.", "Torna all'elenco dei personaggi.", "캐릭터 목록으로 돌아갑니다.", "返回角色列表。", "返回角色清單。"]);
        t.TryAdd("Also matches parts of words.", ["単語の一部にも一致させます。", "Trouve aussi des parties de mots.", "Findet auch Teile von Wörtern.", "También encuentra partes de palabras.", "Trova anche parti di parole.", "단어의 일부와도 일치시킵니다.", "也匹配单词的一部分。", "也比對單字的一部分。"]);
        t.TryAdd("Ignores capital and small letters.", ["大文字と小文字を区別しません。", "Ignore les majuscules et les minuscules.", "Ignoriert Groß- und Kleinschreibung.", "No distingue entre mayúsculas y minúsculas.", "Non distingue tra maiuscole e minuscole.", "대문자와 소문자를 구분하지 않습니다.", "不区分大写和小写字母。", "不區分大寫與小寫字母。"]);
        t.TryAdd("Trades the two schedules.", ["2つのスケジュールを交換します。", "Échange les deux emplois du temps.", "Tauscht die beiden Zeitpläne.", "Intercambia los dos horarios.", "Scambia i due programmi.", "두 일정을 맞바꿉니다.", "交换两份日程。", "交換兩份行程。"]);
        t.TryAdd("Copies the other character's schedule.", ["相手のキャラクターのスケジュールをコピーします。", "Copie l’emploi du temps de l’autre personnage.", "Kopiert den Zeitplan des anderen Charakters.", "Copia el horario del otro personaje.", "Copia il programma dell'altro personaggio.", "상대 캐릭터의 일정을 복사합니다.", "复制另一个角色的日程。", "複製另一個角色的行程。"]);
        t.TryAdd("Edits what is said at this place. This is experimental.", ["この場所で話される台詞を編集します（実験的な機能です）。", "Modifie ce qui est dit à cet endroit, à titre expérimental.", "Bearbeitet, was an diesem Ort gesagt wird (experimentell).", "Edita lo que se dice en este lugar; es una función experimental.", "Modifica cosa viene detto in questo luogo; è una funzione sperimentale.", "이 장소에서 하는 말을 편집하는 실험적 기능입니다.", "编辑在此地点说的话。此功能为实验性功能。", "編輯在此地點說的話。此功能仍屬實驗性質。"]);
        t.TryAdd("Shows what is said at this place. This is experimental.", ["この場所で話される台詞を表示します（実験的な機能です）。", "Affiche ce qui est dit à cet endroit, à titre expérimental.", "Zeigt, was an diesem Ort gesagt wird (experimentell).", "Muestra lo que se dice en este lugar; es una función experimental.", "Mostra cosa viene detto in questo luogo; è una funzione sperimentale.", "이 장소에서 하는 말을 보여주는 실험적 기능입니다.", "显示在此地点说的话。此功能为实验性功能。", "顯示在此地點說的話。此功能仍屬實驗性質。"]);
        t.TryAdd("Moves the character to this place.", ["キャラクターをこの場所に移動します。", "Déplace le personnage à cet endroit.", "Versetzt den Charakter an diesen Ort.", "Mueve al personaje a este lugar.", "Sposta il personaggio in questo luogo.", "캐릭터를 이 장소로 옮깁니다.", "将角色移到此地点。", "將角色移到此地點。"]);
        t.TryAdd("Puts the character here as well, keeping the old place.", ["元の場所を残したまま、ここにもキャラクターを配置します。", "Place aussi le personnage ici, en gardant l’ancien emplacement.", "Stellt den Charakter auch hierhin und behält den alten Ort.", "Pone al personaje también aquí y conserva el lugar anterior.", "Mette il personaggio anche qui, mantenendo il vecchio luogo.", "기존 장소는 유지하고 여기에도 캐릭터를 둡니다.", "让角色也出现在这里，同时保留原地点。", "讓角色也出現在這裡，同時保留原地點。"]);
        t.TryAdd("Leaves the load order unchanged.", ["読み込み順を変更せずに残します。", "Laisse l’ordre de chargement inchangé.", "Lässt die Ladereihenfolge unverändert.", "Deja el orden de carga sin cambios.", "Lascia invariato l'ordine di caricamento.", "불러오기 순서를 바꾸지 않고 그대로 둡니다.", "保持加载顺序不变。", "保持載入順序不變。"]);
        t.TryAdd("Opens the Characters page.", ["キャラクターページを開きます。", "Ouvre la page Personnages.", "Öffnet die Seite „Charaktere“.", "Abre la página Personajes.", "Apre la pagina Personaggi.", "캐릭터 페이지를 엽니다.", "打开“角色”页面。", "開啟「角色」頁面。"]);
        t.TryAdd("Closes this card.", ["このカードを閉じます。", "Ferme cette carte.", "Schließt diese Karte.", "Cierra esta tarjeta.", "Chiude questa scheda.", "이 카드를 닫습니다.", "关闭此卡片。", "關閉此卡片。"]);
    }
}
