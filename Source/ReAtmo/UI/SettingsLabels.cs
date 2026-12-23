using System;
using System.Collections.Generic;

namespace ReAtmo.UI
{
    internal static class SettingsLabels
    {
        private static readonly Dictionary<string, string[]> labels = new Dictionary<string, string[]>
        {
            ["feat_enabled"] = Text("Enabled", "启用", "啟用", "Включено", "有効",
                "Aktiviert", "Activé", "Activado", "Ativado", "Attivo"),
            ["grp_cryogenics"] = Text("Cryogenic tanks", "低温储箱", "低溫貯箱", "Криогенные баки", "極低温タンク",
                "Kryotanks", "Réservoirs cryogéniques", "Tanques criogénicos", "Tanques criogênicos", "Serbatoi criogenici"),
            ["grp_environment"] = Text("Wind and local environment", "风场与局地环境", "風場與局部環境", "Ветер и местные условия", "風と周辺環境",
                "Wind und lokale Umgebung", "Vent et environnement local", "Viento y entorno local", "Vento e ambiente local", "Vento e ambiente locale"),
            ["grp_reflections"] = Text("Vessel reflections", "载具反射", "載具反射", "Отражения на аппаратах", "機体の反射",
                "Fahrzeugreflexionen", "Reflets sur les véhicules", "Reflejos en vehículos", "Reflexos nos veículos", "Riflessi sui veicoli"),
            ["ov_workBudget"] = Text("ReAtmo rendering budget", "ReAtmo 渲染预算", "ReAtmo 算圖預算", "Бюджет рендеринга ReAtmo", "ReAtmo の描画予算",
                "ReAtmo-Renderbudget", "Budget de rendu de ReAtmo", "Presupuesto de renderizado de ReAtmo", "Orçamento de renderização do ReAtmo", "Budget di rendering di ReAtmo"),
            ["set_atmosphere_aurora"] = Text("Auroras", "极光", "極光", "Полярные сияния", "オーロラ",
                "Polarlichter", "Aurores polaires", "Auroras polares", "Auroras polares", "Aurore polari"),
            ["set_atmosphere_auroraBrightness"] = Text("Aurora brightness", "极光亮度", "極光亮度", "Яркость полярного сияния", "オーロラの明るさ",
                "Polarlichthelligkeit", "Luminosité des aurores", "Brillo de las auroras", "Brilho das auroras", "Luminosità delle aurore"),
            ["set_atmosphere_dropletOptics"] = Text("Cloud glories and ice optics", "云层宝光与冰晶光学", "雲層寶光與冰晶光學", "Глории и оптика ледяных кристаллов", "雲の光輪と氷晶光学",
                "Glorien und Eiskristalloptik", "Gloires et optique des cristaux de glace", "Glorias y efectos ópticos del hielo", "Glórias e efeitos ópticos do gelo", "Glorie ed effetti ottici del ghiaccio"),
            ["set_atmosphere_eclipseLighting"] = Text("Eclipse lighting", "日食光照", "日食光照", "Освещение во время затмений", "日食時の照明",
                "Beleuchtung bei Finsternissen", "Éclairage pendant les éclipses", "Iluminación durante eclipses", "Iluminação durante eclipses", "Illuminazione durante le eclissi"),
            ["set_atmosphere_gpuBudget"] = Text("ReAtmo GPU work (%)", "ReAtmo GPU 工作量 (%)", "ReAtmo GPU 工作量 (%)", "Нагрузка ReAtmo на ГП (%)", "ReAtmo の GPU 処理量 (%)",
                "ReAtmo-GPU-Aufwand (%)", "Charge GPU de ReAtmo (%)", "Carga de GPU de ReAtmo (%)", "Carga de GPU do ReAtmo (%)", "Carico GPU di ReAtmo (%)"),
            ["set_atmosphere_moonlight"] = Text("Reflected celestial light", "天体反射光", "天體反射光", "Отражённый свет небесных тел", "天体からの反射光",
                "Reflektiertes Licht von Himmelskörpern", "Lumière réfléchie par les astres", "Luz reflejada por cuerpos celestes", "Luz refletida por corpos celestes", "Luce riflessa dai corpi celesti"),
            ["set_atmosphere_moonShadows"] = Text("Moonlight shadows", "月光阴影", "月光陰影", "Тени в лунном свете", "月明かりによる影",
                "Schatten im Mondlicht", "Ombres au clair de lune", "Sombras a la luz lunar", "Sombras ao luar", "Ombre al chiaro di luna"),
            ["set_atmosphere_oceanReflections"] = Text("Ocean scene reflections", "海面场景反射", "海面場景反射", "Отражение сцены в океане", "海面へのシーンの映り込み",
                "Szenenreflexionen auf dem Meer", "Reflets de la scène sur l’océan", "Reflejos de la escena en el océano", "Reflexos da cena no oceano", "Riflessi della scena sull’oceano"),
            ["set_atmosphere_oceanSpectrum"] = Text("Spectral ocean waves", "频谱海浪", "頻譜海浪", "Спектральные океанские волны", "海洋波のスペクトル",
                "Spektrale Meereswellen", "Vagues océaniques spectrales", "Oleaje oceánico espectral", "Ondas oceânicas espectrais", "Onde oceaniche spettrali"),
            ["set_atmosphere_reflectedLight"] = Text("Moon and planet light", "卫星与行星反射光强度", "衛星與行星反射光強度", "Яркость света лун и планет", "衛星と惑星の反射光の強さ",
                "Lichtstärke von Monden und Planeten", "Intensité de la lumière des lunes et planètes", "Intensidad de la luz de lunas y planetas", "Intensidade da luz de luas e planetas", "Intensità della luce di lune e pianeti"),
            ["set_clouds_volume_autoSteps"] = Text("Automatic cloud step count", "自动调整云层步数", "自動調整雲層步數", "Автоподбор числа шагов для облаков", "雲のサンプル数を自動調整",
                "Automatische Wolkenschrittzahl", "Nombre de pas des nuages automatique", "Pasos de nubes automáticos", "Passos de nuvens automáticos", "Passi delle nuvole automatici"),
            ["set_clouds_volume_lightShafts"] = Text("Cloud light shafts", "云隙光", "雲隙光", "Лучи сквозь облака", "雲間の光芒",
                "Lichtstrahlen durch Wolken", "Rayons à travers les nuages", "Rayos de luz entre nubes", "Raios de luz entre as nuvens", "Raggi di luce tra le nuvole"),
            ["set_clouds_volume_nearDetail"] = Text("Near-field cloud detail", "近景云层细节", "近景雲層細節", "Детализация облаков вблизи", "近距離の雲のディテール",
                "Wolkendetails im Nahbereich", "Détails des nuages proches", "Detalle de nubes cercanas", "Detalhe das nuvens próximas", "Dettaglio delle nuvole vicine"),
            ["set_clouds_volume_stepLength"] = Text("Cloud step length (m)", "云层采样步长（米）", "雲層取樣步長（公尺）", "Длина шага в облаках (м)", "雲のサンプル間隔 (m)",
                "Schrittlänge in Wolken (m)", "Longueur de pas dans les nuages (m)", "Longitud de paso en nubes (m)", "Comprimento do passo nas nuvens (m)", "Lunghezza del passo nelle nuvole (m)"),
            ["set_clouds_volume_targetFps"] = Text("Target frame rate", "目标帧率", "目標影格率", "Целевая частота кадров", "目標フレームレート",
                "Zielbildrate", "Fréquence d’images cible", "Frecuencia de fotogramas objetivo", "Taxa de quadros alvo", "Frequenza dei fotogrammi obiettivo"),
            ["set_clouds_volume_weatherResolution"] = Text("Weather grid resolution", "天气网格分辨率", "天氣網格解析度", "Разрешение погодной сетки", "気象グリッドの解像度",
                "Auflösung des Wetterrasters", "Résolution de la grille météo", "Resolución de la cuadrícula meteorológica", "Resolução da grade meteorológica", "Risoluzione della griglia meteorologica"),
            ["set_cryogenics_frost"] = Text("Tank frost", "储箱结霜", "貯箱結霜", "Иней на баках", "タンクの着霜",
                "Reif auf Tanks", "Givre sur les réservoirs", "Escarcha en los tanques", "Geada nos tanques", "Brina sui serbatoi"),
            ["set_cryogenics_shedIce"] = Text("Ice shedding at ignition", "点火时冰屑脱落", "點火時冰屑剝落", "Осыпание льда при зажигании", "点火時の氷の剥落",
                "Eisabwurf beim Zünden", "Chute de glace à l’allumage", "Desprendimiento de hielo al encender", "Desprendimento de gelo na ignição", "Distacco del ghiaccio all’accensione"),
            ["set_cryogenics_vents"] = Text("Condensation from valves", "排放阀冷凝白雾", "排放閥冷凝白霧", "Конденсат у выпускных клапанов", "ベント弁からの凝結霧",
                "Kondensationsnebel an Entlüftungsventilen", "Condensation aux vannes de dégazage", "Condensación en las válvulas de venteo", "Condensação nas válvulas de ventilação", "Condensa alle valvole di sfiato"),
            ["set_environment_aeroMode"] = Text("Active vessel aerodynamics", "当前载具气动模型", "目前載具的空氣動力模型", "Аэродинамика активного аппарата", "操作中の機体の空力モデル",
                "Aerodynamik des aktiven Fahrzeugs", "Aérodynamique du véhicule actif", "Aerodinámica del vehículo activo", "Aerodinâmica do veículo ativo", "Aerodinamica del veicolo attivo"),
            ["set_environment_affectVessel"] = Text("Include wind in grid and fluid modes", "在点阵和流体模式中计入风速", "在點陣及流體模式中計入風速", "Учитывать ветер в сеточной и потоковой моделях", "グリッド・流体モードで風を考慮",
                "Wind im Raster- und Strömungsmodus berücksichtigen", "Tenir compte du vent en modes grille et fluide", "Incluir el viento en los modos de cuadrícula y fluido", "Incluir vento nos modos de grade e fluido", "Includi il vento nei modi griglia e fluido"),
            ["set_environment_airflowPrecision"] = Text("Vessel airflow grid", "载具气流网格", "載具氣流網格", "Сетка обтекания аппарата", "機体周りの気流グリッド",
                "Strömungsraster am Fahrzeug", "Grille d’écoulement autour du véhicule", "Cuadrícula de flujo alrededor del vehículo", "Grade de fluxo ao redor do veículo", "Griglia del flusso attorno al veicolo"),
            ["set_environment_airWash"] = Text("Low-flying aircraft disturb the sea", "低空飞机下洗扰动海面", "低空飛機的下洗氣流擾動海面", "Воздушный поток от низколетящих самолётов возмущает воду", "低空飛行機の吹き下ろしが水面に波を起こす",
                "Tief fliegende Flugzeuge bewegen die Wasseroberfläche", "Les avions volant bas perturbent la surface de l’eau", "Los aviones a baja altura agitan la superficie del agua", "Aeronaves em voo baixo agitam a superfície da água", "Gli aerei a bassa quota perturbano la superficie dell’acqua"),
            ["set_environment_contrails"] = Text("Aircraft contrails", "飞机凝结尾迹", "飛機凝結尾跡", "Конденсационные следы самолётов", "飛行機雲",
                "Kondensstreifen", "Traînées de condensation", "Estelas de condensación", "Esteiras de condensação", "Scie di condensazione"),
            ["set_environment_evaporation"] = Text("Ocean evaporation and condensation", "海面蒸发与水汽凝结", "海面蒸發與水氣凝結", "Испарение и конденсация над океаном", "海面の蒸発と凝結",
                "Verdunstung und Kondensation über dem Meer", "Évaporation et condensation au-dessus de l’océan", "Evaporación y condensación oceánicas", "Evaporação e condensação sobre o oceano", "Evaporazione e condensazione sopra l’oceano"),
            ["set_environment_haze"] = Text("Boundary-layer fog and aerosol haze", "边界层雾与气溶胶霾", "邊界層霧與氣膠霾", "Туман и аэрозольная дымка в пограничном слое", "境界層の霧とエアロゾルのもや",
                "Nebel und Aerosoldunst in der Grenzschicht", "Brouillard de couche limite et brume d’aérosols", "Niebla de la capa límite y calima de aerosoles", "Nevoeiro da camada limite e névoa de aerossóis", "Nebbia dello strato limite e foschia da aerosol"),
            ["set_environment_interaction"] = Text("Cloud wakes, wheel dust and exhaust spray", "云层扰动、车轮扬尘与喷流扬起的水雾", "雲層擾動、車輪揚塵與噴流揚起的水霧", "Следы в облаках, пыль из-под колёс и брызги от выхлопа", "雲の航跡、車輪の粉じん、排気による水しぶき",
                "Wolkenschleppen, Reifenstaub und durch Abgase aufgewirbeltes Wasser", "Sillages dans les nuages, poussière des roues et embruns dus aux gaz d’échappement", "Estelas en nubes, polvo de las ruedas y rocío del escape", "Esteiras nas nuvens, poeira das rodas e respingos do jato de escape", "Scie nelle nuvole, polvere delle ruote e spruzzi dai gas di scarico"),
            ["set_environment_jetWind"] = Text("Engine exhaust wind", "发动机尾焰近场风", "引擎排氣造成的氣流", "Поток выхлопных газов", "エンジンの排気流",
                "Luftstrom durch Triebwerksabgase", "Souffle des gaz d’échappement", "Flujo del escape del motor", "Fluxo do jato de escape", "Flusso dei gas di scarico"),
            ["set_environment_lens"] = Text("Weather effects on lens", "镜头天气效果", "鏡頭天氣效果", "Влияние погоды на объектив", "天候によるレンズ効果",
                "Wettereffekte auf der Linse", "Effets météo sur l’objectif", "Efectos meteorológicos en la lente", "Efeitos climáticos na lente", "Effetti meteo sull’obiettivo"),
            ["set_environment_optics"] = Text("Heat shimmer, refraction, mirages and stellar scintillation", "热扰动、折射、蜃景与星光闪烁", "熱擾動、折射、海市蜃樓與星光閃爍", "Марево, рефракция, миражи и мерцание звёзд", "陽炎、屈折、蜃気楼と星のまたたき",
                "Hitzeflimmern, Brechung, Fata Morgana und Sternfunkeln", "Scintillement thermique, réfraction, mirages et scintillation des étoiles", "Ondulación térmica, refracción, espejismos y centelleo estelar", "Tremulação térmica, refração, miragens e cintilação estelar", "Tremolio termico, rifrazione, miraggi e scintillio stellare"),
            ["set_environment_rainbow"] = Text("Rainbow in sunlit precipitation", "阳光照亮雨幕时形成彩虹", "陽光照亮雨幕時形成彩虹", "Радуга в освещённых солнцем осадках", "日差しの中の雨にかかる虹",
                "Regenbogen bei Sonnenschein und Niederschlag", "Arc-en-ciel dans les précipitations ensoleillées", "Arcoíris en precipitaciones iluminadas por el Sol", "Arco-íris na precipitação iluminada pelo Sol", "Arcobaleno nelle precipitazioni illuminate dal Sole"),
            ["set_environment_fogBow"] = Text("Fog bows", "雾虹", "霧虹", "Туманные радуги", "白虹",
                "Nebelbögen", "Arcs de brouillard", "Arcos de niebla", "Arcos de neblina", "Archi di nebbia"),
            ["set_environment_reentryPlasma"] = Text("Reentry plasma", "再入等离子体", "再入電漿", "Плазма при входе в атмосферу", "再突入プラズマ",
                "Wiedereintrittsplasma", "Plasma de rentrée", "Plasma de reentrada", "Plasma de reentrada", "Plasma di rientro"),
            ["set_environment_ripples"] = Text("Vessel ripples on sea and puddles", "载具扰动海水与积水", "載具擾動海水與積水", "Рябь от аппаратов на море и в лужах", "機体による海面と水たまりの波紋",
                "Wellen durch Fahrzeuge auf dem Meer und in Pfützen", "Ondulations dues aux véhicules en mer et dans les flaques", "Ondas de vehículos en el mar y en charcos", "Ondulações dos veículos no mar e em poças", "Increspature dei veicoli sul mare e nelle pozzanghere"),
            ["set_environment_shipFoam"] = Text("Ship wakes and foam", "船只尾流与浮沫", "船舶尾流與泡沫", "Кильватерный след и пена", "船の航跡と泡",
                "Schiffsschleppen und Schaum", "Sillages et écume des navires", "Estelas y espuma de barcos", "Esteiras e espuma das embarcações", "Scie e schiuma delle imbarcazioni"),
            ["set_environment_snowCover"] = Text("Snow accumulation", "地面积雪", "地面積雪", "Снежный покров", "積雪",
                "Schneedecke", "Accumulation de neige", "Acumulación de nieve", "Acúmulo de neve", "Accumulo di neve"),
            ["set_environment_sound"] = Text("Procedural rain and thunder audio", "合成雨声和雷声", "合成雨聲與雷聲", "Процедурные звуки дождя и грома", "雨と雷の音を自動生成",
                "Prozedurale Regen- und Donnergeräusche", "Sons procéduraux de pluie et de tonnerre", "Sonidos procedurales de lluvia y truenos", "Sons procedurais de chuva e trovão", "Suoni procedurali di pioggia e tuoni"),
            ["set_environment_terrain"] = Text("Local terrain shadows and rain shadow", "近地地形投影与雨影", "近地地形陰影與雨影", "Локальные тени рельефа и дождевая тень", "地形の影と雨陰",
                "Lokaler Geländeschatten und Regenschatten", "Ombres locales du relief et ombre pluviométrique", "Sombras locales del terreno y sombra orográfica", "Sombras locais do terreno e sombra de chuva", "Ombre locali del terreno e ombra pluviometrica"),
            ["set_environment_tornadoes"] = Text("Tornadoes", "龙卷风", "龍捲風", "Торнадо", "竜巻",
                "Tornados", "Tornades", "Tornados", "Tornados", "Tornado"),
            ["set_environment_trailSmoke"] = Text("Volumetric booster smoke", "助推器体积烟迹", "助推器體積煙跡", "Объёмный дым ускорителей", "ブースターの体積煙",
                "Volumetrische Rauchspuren von Boostern", "Fumée volumétrique des propulseurs d’appoint", "Humo volumétrico de propulsores auxiliares", "Fumaça volumétrica dos propulsores auxiliares", "Fumo volumetrico dei razzi ausiliari"),
            ["set_environment_waterQuality"] = Text("Water simulation quality", "水体模拟质量", "水體模擬品質", "Качество моделирования воды", "水面シミュレーションの品質",
                "Qualität der Wassersimulation", "Qualité de simulation de l’eau", "Calidad de simulación del agua", "Qualidade da simulação da água", "Qualità della simulazione dell’acqua"),
            ["set_environment_waterRange"] = Text("Water simulation range", "水体模拟范围", "水體模擬範圍", "Дальность моделирования воды", "水面シミュレーションの範囲",
                "Reichweite der Wassersimulation", "Portée de la simulation de l’eau", "Alcance de simulación del agua", "Alcance da simulação da água", "Portata della simulazione dell’acqua"),
            ["set_environment_waterResponse"] = Text("Water response strength", "水体扰动强度", "水體擾動強度", "Интенсивность возмущений воды", "水面の反応の強さ",
                "Stärke der Wasserreaktion", "Intensité de la réaction de l’eau", "Intensidad de respuesta del agua", "Intensidade da resposta da água", "Intensità della risposta dell’acqua"),
            ["set_environment_waveForce"] = Text("Wave forces on active floating vessel", "海浪影响当前漂浮载具", "海浪影響目前漂浮的載具", "Воздействие волн на активный плавучий аппарат", "操作中の浮遊機体に波の力を加える",
                "Wellenkräfte auf das aktive schwimmende Fahrzeug", "Forces des vagues sur le véhicule flottant actif", "Fuerza de las olas sobre el vehículo flotante activo", "Força das ondas sobre o veículo flutuante ativo", "Forze delle onde sul veicolo galleggiante attivo"),
            ["set_environment_weather"] = Text("Rain, snow, mist and lightning (exact composite)", "雨雪、雨雾与闪电（精确合成）", "雨雪、雨霧與閃電（精確合成）", "Дождь, снег, туман и молнии (точное наложение)", "雨、雪、霧、稲妻（精密合成）",
                "Regen, Schnee, Nebel und Blitze (exakte Komposition)", "Pluie, neige, brume et éclairs (composition exacte)", "Lluvia, nieve, niebla y rayos (composición exacta)", "Chuva, neve, névoa e raios (composição exata)", "Pioggia, neve, foschia e fulmini (composizione esatta)"),
            ["set_environment_wetGrip"] = Text("Rain and snow reduce wheel grip", "雨雪降低车轮抓地力", "雨雪降低車輪抓地力", "Дождь и снег снижают сцепление колёс", "雨や雪で車輪のグリップが低下",
                "Regen und Schnee verringern die Reifenhaftung", "La pluie et la neige réduisent l’adhérence des roues", "La lluvia y la nieve reducen el agarre de las ruedas", "Chuva e neve reduzem a aderência das rodas", "Pioggia e neve riducono l’aderenza delle ruote"),
            ["set_environment_wind"] = Text("Wind field", "风场", "風場", "Поле ветра", "風の場",
                "Windfeld", "Champ de vent", "Campo de viento", "Campo de vento", "Campo di vento"),
            ["set_sunflare_exhaustFlare"] = Text("Engine lens flare", "发动机尾焰镜头光晕", "引擎尾焰鏡頭光暈", "Блики от выхлопа двигателей", "エンジン排気のレンズフレア",
                "Linsenreflexe durch Triebwerksabgase", "Reflets d’objectif dus aux gaz d’échappement", "Destello de lente de los motores", "Reflexo de lente dos motores", "Riflesso nell’obiettivo dei motori"),
            ["opt_aero_low"] = Text("Stock", "原版气动", "原版空氣動力", "Стандартная модель", "標準",
                "Standard", "Modèle d’origine", "Modelo original", "Modelo original", "Modello originale"),
            ["opt_aero_grid"] = Text("Projected grid", "部件点阵", "零件點陣", "Проекционная сетка", "投影グリッド",
                "Projektionsraster", "Grille projetée", "Cuadrícula proyectada", "Grade projetada", "Griglia proiettata"),
            ["opt_aero_fluid"] = Text("Fluid simulation", "流体模拟", "流體模擬", "Моделирование потока", "流体シミュレーション",
                "Strömungssimulation", "Simulation de fluide", "Simulación de fluidos", "Simulação de fluidos", "Simulazione dei fluidi"),
            ["opt_fps_off"] = Text("Off", "关闭", "關閉", "Выкл.", "オフ",
                "Aus", "Désactivé", "Desactivado", "Desativado", "Disattivato"),
            ["opt_fps_30"] = new[] { "30" },
            ["opt_fps_45"] = new[] { "45" },
            ["opt_fps_60"] = new[] { "60" },
            ["opt_fps_90"] = new[] { "90" },
            ["opt_fps_120"] = new[] { "120" },
            ["opt_weather_16"] = new[] { "16384" },
            ["opt_weather_32"] = new[] { "32768" },
            ["opt_weather_64"] = new[] { "65536" },
            ["opt_water_high"] = Text("High", "高", "高", "Высокое", "高",
                "Hoch", "Élevée", "Alta", "Alta", "Alta"),
            ["opt_water_higher"] = Text("Higher", "更高", "更高", "Повышенное", "より高い",
                "Höher", "Supérieure", "Superior", "Superior", "Superiore"),
            ["opt_water_ultra"] = Text("Ultra", "超高", "超高", "Ультра", "ウルトラ",
                "Ultra", "Ultra", "Ultra", "Ultra", "Ultra"),
            ["opt_water_very_high"] = Text("Very high", "极高", "極高", "Очень высокое", "最高",
                "Sehr hoch", "Très élevée", "Muy alta", "Muito alta", "Molto alta"),
            ["opt_water_extreme"] = Text("Extreme", "极限", "極限", "Экстремальное", "極限",
                "Extrem", "Extrême", "Extrema", "Extrema", "Estrema"),
            ["opt_water_wide"] = Text("Wide", "广", "廣", "Большая", "広い",
                "Weit", "Étendue", "Amplio", "Amplo", "Ampia"),
            ["opt_water_wider"] = Text("Wider", "更广", "更廣", "Увеличенная", "より広い",
                "Weiter", "Plus étendue", "Más amplio", "Mais amplo", "Più ampia"),
            ["opt_water_widest"] = Text("Widest", "最广", "最廣", "Максимальная", "最大",
                "Am weitesten", "Maximale", "Máximo", "Máximo", "Massima"),
            ["opt_water_subtle"] = Text("Subtle", "轻微", "輕微", "Слабая", "弱い",
                "Dezent", "Légère", "Suave", "Sutil", "Leggera"),
            ["opt_water_realistic"] = Text("Realistic", "真实", "真實", "Реалистичная", "現実的",
                "Realistisch", "Réaliste", "Realista", "Realista", "Realistica"),
            ["opt_water_strong"] = Text("Strong", "强烈", "強烈", "Сильная", "強い",
                "Stark", "Forte", "Fuerte", "Forte", "Forte"),
            ["tunnel_open"] = Text("Open 2D wind tunnel", "打开二维风洞", "開啟二維風洞", "Открыть двумерную аэротрубу", "2D 風洞を開く",
                "2D-Windkanal öffnen", "Ouvrir la soufflerie 2D", "Abrir el túnel de viento 2D", "Abrir túnel de vento 2D", "Apri la galleria del vento 2D"),
            ["tunnel_close"] = Text("Close wind tunnel", "关闭风洞", "關閉風洞", "Закрыть аэротрубу", "風洞を閉じる",
                "Windkanal schließen", "Fermer la soufflerie", "Cerrar el túnel de viento", "Fechar túnel de vento", "Chiudi la galleria del vento"),
            ["tunnel_aoa"] = Text("Angle of attack", "迎角", "攻角", "Угол атаки", "迎角",
                "Anstellwinkel", "Angle d’attaque", "Ángulo de ataque", "Ângulo de ataque", "Angolo d’attacco"),
            ["tunnel_forces"] = Text("Estimated lift / drag", "估算升力 / 阻力", "估算升力 / 阻力", "Расчётная подъёмная сила / сопротивление", "推定揚力 / 抗力",
                "Geschätzter Auftrieb / Luftwiderstand", "Portance et traînée estimées", "Sustentación y resistencia estimadas", "Sustentação e arrasto estimados", "Portanza e resistenza stimate"),
            ["tunnel_hint"] = Text("Sea-level side view. Blue is slow, red is fast. Stock previews grid loads. Fluid uses low-speed 2D flow and blends to grid loads at high Mach.",
                "海平面侧视流场，蓝慢红快。原版模式下预览点阵升阻力。流体模式使用低速二维流场，高马赫数过渡到点阵。",
                "海平面側視流場，藍慢紅快。原版模式預覽點陣升阻力。流體模式在低速使用二維流場，高馬赫數時過渡至點陣。",
                "Вид сбоку на уровне моря. Синий цвет — низкая скорость, красный — высокая. Стандартная модель показывает нагрузки по сетке. Потоковая модель использует двумерное течение на малых скоростях и плавно переходит к сетке при больших числах Маха.",
                "海面高度での側面図。青は低速、赤は高速。標準モードはグリッドによる荷重を表示します。流体モードは低速では 2D 流れを使い、高マッハ域ではグリッドによる荷重へ移行します。",
                "Seitenansicht auf Meereshöhe. Blau steht für niedrige, Rot für hohe Geschwindigkeit. Standard zeigt Rasterlasten. Der Strömungsmodus nutzt bei geringer Geschwindigkeit eine 2D-Strömung und geht bei hohen Machzahlen zu Rasterlasten über.",
                "Vue de côté au niveau de la mer. Bleu pour les faibles vitesses, rouge pour les vitesses élevées. Le mode d’origine affiche les efforts calculés sur la grille. Le mode fluide passe progressivement d’un écoulement 2D à basse vitesse aux efforts sur la grille à Mach élevé.",
                "Vista lateral al nivel del mar. Azul para velocidades bajas y rojo para altas. El modo original muestra las cargas de la cuadrícula. El modo fluido usa flujo 2D a baja velocidad y pasa gradualmente a cargas de cuadrícula a Mach alto.",
                "Vista lateral ao nível do mar. Azul indica velocidade baixa, vermelho indica alta. O modo original exibe as cargas calculadas pela grade. O modo fluido usa fluxo 2D em baixa velocidade e passa gradualmente às cargas da grade em Mach elevado.",
                "Vista laterale al livello del mare. Blu per le basse velocità, rosso per le alte. Il modello originale mostra i carichi della griglia. Il modo fluido usa un flusso 2D a bassa velocità e passa gradualmente ai carichi della griglia a Mach elevato."),
        };

        public static string Get(string key, string language)
        {
            if (!labels.TryGetValue(key, out string[] translations)) return null;
            return translations.Length == 1 ? translations[0] : translations[LanguageIndex(language)];
        }

        private static int LanguageIndex(string language)
        {
            if (string.IsNullOrEmpty(language)) return 0;
            string locale = language.ToLowerInvariant().Replace('_', '-');
            if (locale == "zh-tw" || locale == "zh-hk" || locale == "zh-mo" ||
                locale == "zh-hant" || locale.StartsWith("zh-hant-", StringComparison.Ordinal))
                return 2;

            int separator = locale.IndexOf('-');
            string twoLetterCode = separator < 0 ? locale : locale.Substring(0, separator);
            switch (twoLetterCode)
            {
                case "zh": return 1;
                case "ru": return 3;
                case "ja": return 4;
                case "de": return 5;
                case "fr": return 6;
                case "es": return 7;
                case "pt": return 8;
                case "it": return 9;
                default: return 0;
            }
        }

        private static string[] Text(string en, string zhCn, string zhTw, string ru, string ja,
            string de, string fr, string es, string ptBr, string it)
        {
            return new[] { en, zhCn, zhTw, ru, ja, de, fr, es, ptBr, it };
        }
    }
}
