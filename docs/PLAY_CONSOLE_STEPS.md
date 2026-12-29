# AR Coin Drive — шаги в Google Play Console

Всё, что нужно загрузить и вставить, уже готово. Идите по порядку.

## Файлы

| Что | Где |
|---|---|
| Сборка для закрытого теста (только тестовая реклама) | `build/ARCoinDrive-1.0-5-testing.aab`, versionCode 5 |
| Отладочные символы (для Play, чтобы не было предупреждения) | `build/ARCoinDrive-1.0-5-testing-*.symbols.zip` |
| Иконка 512×512 | `build/store-art/icon-512.png` |
| Баннер 1024×500 (Feature graphic) | `build/store-art/feature-graphic-1024x500.jpg` |
| Скриншоты телефона 1920×1080, по порядку | `build/store-art/screenshot-1.jpg` … `screenshot-8.jpg` |

Скриншоты горизонтальные, так лучше видно гонку. Play принимает и горизонтальные, и вертикальные.

Как пересобрать картинки после изменений графики:
1. Unity `-executeMethod ARCoinDriveRelease.BuildUiCapture -buildTarget Win64`.
2. Запустить `build/uicapture/ARCoinDrive.exe -branding`, затем `tools/BrandingCompose.ps1`: иконка и логотип заставки из рендера машины и монеты.
3. Запустить `build/uicapture/ARCoinDrive.exe -storeart`. Около минуты игра идёт на весь экран.
4. Выполнить `tools/StoreArtCompose.ps1`.

## 1. Создать приложение

All apps → Create app:
- App name: **AR Coin Drive**
- Default language: **English (United States) – en-US**
- App or game: **Game**; Free or paid: **Free**
- Отметить согласия (Developer Program Policies, US export laws).
- Имя пакета: **`com.thelightcome.arcoindrive`**. Отдельного поля для него нет. Play берёт его из первого загруженного AAB, и после этого его нельзя поменять. Старые сборки `com.arcoindrive.game` (1.0-1…1.0-3) больше не загружайте.

## 2. Store listing (Grow → Store presence → Main store listing)

- **App name:** AR Coin Drive
- **Short description** (до 80 символов):

  ```
  Race real cars on full circuits or on your own floor in AR. Car battles too.
  ```

- **Full description:**

  ```
  Real cars, real circuits, and your own floor as the track. AR Coin Drive puts realistic race cars on full-size circuits and, on ARCore phones, on a track laid out across your room.

  RACE
  • Three full-size circuits: Pine Valley in the forest hills, Red Mesa in the desert and the Bayside waterfront
  • One-minute laps against up to 3 computer rivals on Easy, Normal or Hard
  • Brake before the corners and stay on the asphalt: grass and gravel slow you down
  • Drive through coins for a speed boost

  BATTLE
  • Car battles in a shrinking ring
  • Ram with your nose, side hits hurt most
  • Wreck rivals or push them out: first to three knockouts wins

  PLAY IN AR
  • On ARCore phones: 13 tracks in 4 sizes on your real floor, from a 2 m square to a 25 m Marathon lap
  • Every track shows how much floor it needs before you place it
  • No AR? The three circuits work on any phone

  CAMERAS, FRIENDS AND GARAGE
  • Behind the car, cockpit or TV cameras around the circuit
  • Local multiplayer: up to 4 players on the same Wi-Fi or hotspot
  • Eight realistic cars: hot hatch, sports coupe, muscle car, supercar, rally-raid truck, classic wedge supercar, hypercar and Le Mans prototype
  • Upgrade the engine, tyres and weight, repair wear, pick paint, finish, rims, spoiler and stripes

  The game contains ads. The optional VIP pass removes ads and doubles the coins you earn.
  ```

- **App icon:** `icon-512.png`; **Feature graphic:** `feature-graphic-1024x500.jpg`
- **Phone screenshots:** `screenshot-1.jpg` … `screenshot-8.jpg`, в этом порядке.
- Store settings: Category **Games → Racing**; Tags: Racing, Augmented reality, Casual; Contact email: ваш gmail; Website можно оставить пустым.

## 3. App content (Policy → App content)

| Раздел | Ответ |
|---|---|
| Privacy policy | `https://docs.google.com/document/d/e/2PACX-1vQC9oA5-f4n4TVwz0G8_WTuk_a2wLmmRno5B0NewYHIg4PUXv_c3BSojrKTB8_GQOxlbXIIXtYoDhcB/pub` |
| App access | All functionality is available without special access |
| Ads | **Yes, my app contains ads** |
| Advertising ID | **Yes**, цель: **Advertising or marketing** (рекламный SDK использует AD_ID) |
| Content rating | Анкета IARC: категория **Game**. Мультяшные гонки и столкновения игрушечных машин, крови нет. Азартных игр нет. Общения между игроками нет (игра только по локальной сети, без чата). Покупки в приложении: **да**. Ожидается Everyone / PEGI 3 |
| Target audience and content | Возрастные группы: **13–15, 16–17, 18+** (не младше 13). В программе Families не участвуем |
| Appeals to children | **Нет** |
| News app / COVID / Government / Financial / Health | Нет |
| Data safety | См. ниже |

### Data safety

Быстрый способ: Data safety → **Import from CSV** → `build/data_safety_arcoindrive.csv`. В нём уже стоят все ответы ниже, останется проверить и нажать Save. Вручную:

- Does your app collect or share user data? **Yes**.
- All data encrypted in transit? **Yes**.
- Way to request deletion? **No**: аккаунтов нет, данные игры хранятся на устройстве и удаляются вместе с приложением.
- Собираемые данные. Для всех ставим: **Collected** и **Shared**, сбор **required** (пользователь не может его отключить). Цели: **Advertising or marketing**, **Analytics**, **Fraud prevention, security and compliance**.
  - **Location → Approximate location** (по IP-адресу, через AdMob)
  - **App activity → App interactions** (AdMob)
  - **App info and performance → Diagnostics** (AdMob)
  - **Device or other IDs** (рекламный ID, AdMob)
- **Financial info → Purchase history**: Collected, не Shared, цель **App functionality** (покупки через Google Play).
- Камера: изображения обрабатываются только на устройстве и никуда не отправляются, поэтому в Data safety её **не указываем**.

## 4. Товары (Monetize → Products → In-app products)

Product ID вводите точно так, маленькими буквами. Тип у всех трёх: разовая покупка (не подписка).

| Product ID | Name | Description | Цена |
|---|---|---|---|
| `vip_pass` | VIP Pass | No ads and double coins forever. | ~$3.99 |
| `car_stinger` | Stinger | Premium sports car for your garage. | ~$2.99 |
| `car_apex` | Apex | Premium supercar for your garage. | ~$4.99 |

Цены можно поставить свои: игра показывает цену из Google Play. Затем нажмите **Activate** у каждого товара.

## 5. AdMob

1. **Privacy & messaging → GDPR (European regulations)**: создайте сообщение для приложения AR Coin Drive и опубликуйте его. Без него игроки из ЕЭЗ и Великобритании не увидят окно согласия, и реклама им показываться не будет.
2. После публикации в Play: **Apps → App settings → Add app store details**, привяжите приложение к странице в Google Play.

## 6. Закрытое тестирование (Test and release → Testing → Closed testing)

1. Create track (или используйте «Closed testing – Alpha»).
2. Testers: создайте список email минимум из **12 человек**, сохраните ссылку для участия и разошлите её.
3. Countries: выберите страны.
4. Create release → загрузите `ARCoinDrive-1.0-5-testing.aab`. При первой загрузке согласитесь на **Play App Signing**: Google хранит ключ подписи приложения, а наш ключ TheLightCome становится ключом загрузки (тот же, что у Fruit Tree).
5. Символы: после загрузки откройте App bundle explorer → выберите версию 5 → Downloads → **Native debug symbols** → загрузите `.symbols.zip`. Предупреждение про deobfuscation file можно игнорировать: R8/ProGuard не используется.
6. Release name: `1.0 (5) test ads`; Release notes:

   ```
   <en-US>
   First test build. Ads in this build are Google test ads.
   </en-US>
   ```

7. Review release → Start rollout. После проверки Google тестировщики смогут установить игру. Тест должен идти **14 дней** с 12+ активными участниками, только после этого откроется заявка на продакшн.
8. License testing (Settings → License testing): добавьте свой gmail, чтобы проверять покупки без списания денег.

## 7. После закрытого теста — продакшн

1. Скажите мне, и я соберу **Production AAB** с настоящей рекламой и **versionCode 6** (`ARCoinDriveRelease.BuildBundle`).
2. Apply for production → загрузите его в Production.
3. В AdMob привяжите приложение к Play (шаг 5.2). Если указан сайт разработчика, добавьте на него `app-ads.txt` (строку покажет AdMob).
