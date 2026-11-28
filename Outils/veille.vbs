' Lance la veille Centre PC sans fenetre (icone dans la barre des taches). Utilise par le raccourci du dossier Demarrage.
Set fso = CreateObject("Scripting.FileSystemObject")
dossier = fso.GetParentFolderName(WScript.ScriptFullName)
Set sh = CreateObject("WScript.Shell")
sh.Run "powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File """ & dossier & "\veille.ps1""", 0, False
