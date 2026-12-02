Укупно: 11, успешно: 11, неуспешно: 0

| Резултат | Тест | Опис | Напомена |
|---|---|---|---|
| ✅ PASS | `PrintIntegrationTests.Environment_` | Окружење: виртуелни „Canon“ је ПОДРАЗУМЕВАНИ штампач, „HP“ постоји |  |
| ✅ PASS | `PrintIntegrationTests.MakeInputs` | Прављење пробних PDF извода са српском ћирилицом и латиницом (уграђени фонтови) |  |
| ✅ PASS | `PrintIntegrationTests.PrintGoesOnlyToHp` | Штампа извода (растер 600 dpi) иде ИСКЉУЧИВО на HP иако је Canon подразумевани |  |
| ✅ PASS | `PrintIntegrationTests.NoFallback` | Непостојећи штампач и празан назив: одбијено ПРЕ слања, ништа у редовима, ништа на Canon-у |  |
| ✅ PASS | `PrintIntegrationTests.PausedPrinterDetected` | Паузиран штампач се препознаје као неспреман |  |
| ✅ PASS | `PrintIntegrationTests.EndToEndPausedThenResumed` | Цео ток (SQLite + DPAPI архива + Windows ред): штампач паузиран → изводи чекају; наставак → штампају се по једном |  |
| ✅ PASS | `PrintIntegrationTests.CrashRecoveryWithRealSpooler` | Неочекивано гашење током штампе: после рестарта посао се проналази у Windows реду, без дупликата |  |
| ✅ PASS | `PrintIntegrationTests.JobCancelledByUser` | Посао обрисан из Windows реда пре штампе: извод „За проверу“, нема аутоматског поновног слања |  |
| ✅ PASS | `PrintIntegrationTests.ManyThroughRealQueue` | Више извода истовремено кроз прави ред (5): сваки тачно једном |  |
| ✅ PASS | `PrintIntegrationTests.TestPage` | Пробна страна (сва слова) – штампа на HP и слика за преглед |  |
| ✅ PASS | `PrintIntegrationTests.Secrets` | Шифровано чување тајних података (DPAPI) |  |
