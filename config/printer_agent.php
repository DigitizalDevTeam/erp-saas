<?php

/*
 * Windows POS Printer Agent (printer-agent/). Bump "version" together with <Version> in
 * printer-agent/PosPrinterAgent.csproj and upload the MSI built by printer-agent/installer/build.ps1
 * to public/downloads/print-agent/ under the "file" name below.
 */
return [
    'version' => '1.3.0',
    'file' => 'downloads/print-agent/PosPrinterAgent-Setup.msi',
];
