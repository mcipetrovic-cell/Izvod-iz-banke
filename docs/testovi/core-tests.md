Укупно: 42, успешно: 42, неуспешно: 0

| Резултат | Тест | Опис | Напомена |
|---|---|---|---|
| ✅ PASS | `GmailJsonTests.ParseRaiffeisenShape` | Gmail API: структура поруке Raiffeisen (тело HTML + PDF + XML) – заглавља у изворном редоследу |  |
| ✅ PASS | `GmailJsonTests.Base64AndList` | Gmail API: Base64URL декодирање и листа порука са страничењем |  |
| ✅ PASS | `ProcessorTests.BothBanksPrintedOnce` | Пријем извода обе банке: штампа се по један PDF, XML и тело поруке се не штампају |  |
| ✅ PASS | `ProcessorTests.CanonDefaultNeverUsed` | Canon је подразумевани штампач: штампа иде ИСКЉУЧИВО на HP |  |
| ✅ PASS | `ProcessorTests.MissingHpNoFallback` | HP штампач уклоњен/преименован: ништа се не штампа (ни на Canon), изводи чекају |  |
| ✅ PASS | `ProcessorTests.BlankPrinterNoPrint` | Празан назив штампача у подешавањима: ништа се не штампа |  |
| ✅ PASS | `ProcessorTests.DriverChangedBlocks` | Промењен драјвер наменског штампача: штампа се блокира до потврде |  |
| ✅ PASS | `ProcessorTests.ManyAtOnce` | Пријем више извода истовремено (10): сваки се штампа тачно једном, по реду пријема |  |
| ✅ PASS | `ProcessorTests.SameMessageAgainAndRestart` | Поновни пријем исте поруке и рестарт апликације: нема поновне штампе |  |
| ✅ PASS | `ProcessorTests.SameContentNewMessage` | Исти извод (исти садржај) стигне у новој поруци: евидентира се као дупликат и НЕ штампа |  |
| ✅ PASS | `ProcessorTests.SameKeyDifferentContent` | Исти број/датум извода, а различит садржај: за проверу, не штампа се аутоматски |  |
| ✅ PASS | `ProcessorTests.CrashAfterSubmitJobInQueue` | Пад апликације после уписа „Шаље се“, посао ЈЕСТЕ у реду: прати се, без новог посла |  |
| ✅ PASS | `ProcessorTests.CrashAfterSubmitUnknownOutcome` | Пад апликације током слања, посао НИЈЕ у реду: „За проверу“, никад аутоматско поновно штампање |  |
| ✅ PASS | `ProcessorTests.AmbiguousSubmitError` | Грешка драјвера после почетка слања: ако посао постоји – прати се; ако не постоји – за проверу |  |
| ✅ PASS | `ProcessorTests.PrinterOfflineThenOnline` | Искључен штампач / нема папира пре слања: извод остаје у реду апликације и штампа се кад се проблем отклони |  |
| ✅ PASS | `ProcessorTests.JobErrorInQueueNoDuplicates` | Грешка штампача док је посао у Windows реду: посао се прати, нема дупликата у реду |  |
| ✅ PASS | `ProcessorTests.JobDeletedFromQueue` | Посао обрисан из Windows реда пре штампе: за проверу |  |
| ✅ PASS | `ProcessorTests.JobVanishedWhilePrinterNotReady` | Посао нестао из реда док је штампач паузиран/искључен: за проверу (није могао бити одштампан) |  |
| ✅ PASS | `ProcessorTests.InternetDown` | Прекид интернет везе: последња провера се не помера; по повратку везе преузима се све пропуштено |  |
| ✅ PASS | `ProcessorTests.ComputerOff` | Извод стигао док је рачунар искључен: штампа се при следећем покретању |  |
| ✅ PASS | `ProcessorTests.StartDateRespected` | Почетни датум при инсталацији: старији изводи се не преузимају нити штампају |  |
| ✅ PASS | `ProcessorTests.PauseResume` | Пауза аутоматског штампања: изводи се преузимају, али не штампају до наставка |  |
| ✅ PASS | `ProcessorTests.ManualReprint` | Ручно поновно штампање: нови посао са новим називом, само на HP |  |
| ✅ PASS | `ProcessorTests.SpoofedSender` | Непотврђен пошиљалац (лажни From): не штампа се аутоматски, означен за проверу |  |
| ✅ PASS | `ProcessorTests.InvalidPdfRejected` | Прилог који није исправан PDF: одбијен, не штампа се |  |
| ✅ PASS | `ProcessorTests.MessageErrorRetried` | Неочекивана грешка у једној поруци: порука се не губи, покушава се поново |  |
| ✅ PASS | `ProcessorTests.RetentionAndRefetch` | Рок чувања архиве: стара датотека се брише, а ручна штампа је поново преузима из поште уз проверу SHA-256 |  |
| ✅ PASS | `ProcessorTests.MailSourceIsReadOnly` | Апликација не мења поруке: користи се само читање (интерфејс нема операције измене) |  |
| ✅ PASS | `RulesTests.IdentifySenders` | Препознавање пошиљалаца – тачна адреса, без обзира на велика/мала слова |  |
| ✅ PASS | `RulesTests.ParseNlb` | NLB: датум и рачун из назива „20261201 205000000012345678.pdf“ |  |
| ✅ PASS | `RulesTests.ParseRaiffeisen` | Raiffeisen: рачун, број извода и датум из назива и тела поруке |  |
| ✅ PASS | `RulesTests.CandidatePartsOnlyPdf` | Штампају се само PDF прилози; XML и остало се одбацују, без обзира на MIME тип |  |
| ✅ PASS | `RulesTests.PdfFormatCheck` | Провера PDF формата: заглавље %PDF и %%EOF, величина |  |
| ✅ PASS | `RulesTests.FontSummary` | Преглед фонтова у PDF-у (уграђени/неуграђени) |  |
| ✅ PASS | `RulesTests.AuthPass` | Аутентичност: DMARC/DKIM pass за домен банке се прихвата |  |
| ✅ PASS | `RulesTests.AuthFail` | Аутентичност: лажни пошиљалац (само текст у From) се одбија |  |
| ✅ PASS | `RulesTests.AuthSpoofedHeaderIgnored` | Аутентичност: подметнуто „pass“ заглавље испод Gmail-овог се игнорише |  |
| ✅ PASS | `RulesTests.PrinterGuardRules` | Штампач: празан назив, непостојећи штампач, промењен драјвер и неспреман штампач блокирају штампу |  |
| ✅ PASS | `StoreTests.UniqueMessagePart` | Евиденција: исти прилог исте поруке не може се уписати двапут (јединствени кључ) |  |
| ✅ PASS | `StoreTests.ShaAndRoundTrip` | Евиденција: претрага по SHA-256 игнорише дупликате; упис/читање свих поља |  |
| ✅ PASS | `StoreTests.SettingsAndSeen` | Евиденција: подешавања и прегледане поруке |  |
| ✅ PASS | `StoreTests.SqliteDurableAcrossRestart` | SQLite: стварно затварање и поновно отварање базе (рестарт рачунара) – нема поновне штампе |  |
