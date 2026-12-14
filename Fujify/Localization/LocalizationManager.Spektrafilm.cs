/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;

namespace Fujify.Localization
{
    /// <summary>
    /// The Spektrafilm tuning panel's copy in all twelve languages. Kept in one
    /// table so a missing translation is visible next to its siblings; the
    /// catalogue tests walk every label key in every language.
    /// </summary>
    public partial class LocalizationManager
    {
        internal static readonly string[] SpektrafilmLanguageOrder =
        {
            "en", "fr", "es", "de", "it", "ja", "zh", "pt", "ko", "nl", "ru", "pl"
        };

        internal static readonly Dictionary<string, string[]> SpektrafilmStrings =
            new(StringComparer.Ordinal)
            {
                // Panel chrome
                ["CamSpektrafilmControlsHeader"] = new[]
                {
                    "FILM TUNING", "RÉGLAGES SPEKTRAFILM", "AJUSTES SPEKTRAFILM",
                    "SPEKTRAFILM-EINSTELLUNGEN", "IMPOSTAZIONI SPEKTRAFILM", "フィルム調整",
                    "胶片调校", "AJUSTES SPEKTRAFILM", "필름 튜닝", "SPEKTRAFILM-AFSTEMMING",
                    "НАСТРОЙКА SPEKTRAFILM", "STROJENIE SPEKTRAFILM"
                },
                ["CamSpektrafilmReset"] = new[]
                {
                    "Reset", "Réinitialiser", "Reiniciar", "Zurücksetzen", "Ripristina",
                    "リセット", "重置", "Redefinir", "재설정", "Herstellen", "Сбросить", "Resetuj"
                },
                ["CamSpektrafilmGroupFilm"] = new[]
                {
                    "Film", "Film", "Película", "Film", "Pellicola", "フィルム",
                    "胶片", "Filme", "필름", "Film", "Плёнка", "Film"
                },
                ["CamSpektrafilmGroupPrint"] = new[]
                {
                    "Print", "Tirage", "Copia", "Abzug", "Stampa", "プリント",
                    "照片", "Impressão", "인화", "Afdruk", "Отпечаток", "Odbitka"
                },
                ["CamSpektrafilmGroupScan"] = new[]
                {
                    "Scan", "Numérisation", "Escaneado", "Scan", "Scansione", "スキャン",
                    "扫描", "Digitalização", "스캔", "Scan", "Сканирование", "Skan"
                },

                // Film
                ["CamSpektrafilmFilmExposure"] = new[]
                {
                    "Film Exposure Compensation", "Compensation d'exposition du film",
                    "Compensación de exposición de la película", "Filmbelichtungskorrektur",
                    "Compensazione esposizione pellicola", "フィルム露出補正", "胶片曝光补偿",
                    "Compensação de exposição do filme", "필름 노출 보정", "Filmbelichtingscompensatie",
                    "Компенсация экспозиции плёнки", "Kompensacja ekspozycji filmu"
                },
                ["CamSpektrafilmFilmGamma"] = new[]
                {
                    "Film Density Curve Gamma", "Gamma de la courbe de densité du film",
                    "Gamma de la curva de densidad de la película", "Gamma der Filmdichtekurve",
                    "Gamma della curva di densità pellicola", "フィルム濃度曲線ガンマ",
                    "胶片密度曲线伽马", "Gama da curva de densidade do filme", "필름 농도 곡선 감마",
                    "Gamma van de filmdichtheidscurve", "Гамма кривой плотности плёнки",
                    "Gamma krzywej gęstości filmu"
                },
                ["CamSpektrafilmFilmDyeOrder"] = new[]
                {
                    "Film Dye Channel Order", "Ordre des couches de colorant du film",
                    "Orden de capas de colorante de la película", "Farbstoffkanal-Reihenfolge des Films",
                    "Ordine canali coloranti pellicola", "フィルム色素チャンネル順", "胶片染料通道顺序",
                    "Ordem dos canais de corante do filme", "필름 염료 채널 순서",
                    "Kleurstofkanaalvolgorde van de film", "Порядок каналов красителя плёнки",
                    "Kolejność kanałów barwnika filmu"
                },
                ["CamSpektrafilmDirEnabled"] = new[]
                {
                    "DIR Inhibition", "Inhibition DIR", "Inhibición DIR", "DIR-Hemmung",
                    "Inibizione DIR", "DIR抑制", "DIR 抑制", "Inibição DIR", "DIR 억제",
                    "DIR-remming", "Подавление DIR", "Hamowanie DIR"
                },
                ["CamSpektrafilmDirAmount"] = new[]
                {
                    "Inhibition Strength", "Force d'inhibition", "Intensidad de inhibición",
                    "Hemmungsstärke", "Intensità inibizione", "抑制強度", "抑制强度",
                    "Intensidade da inibição", "억제 강도", "Remmingssterkte", "Сила подавления",
                    "Siła hamowania"
                },
                ["CamSpektrafilmDirSameLayer"] = new[]
                {
                    "Same-Layer Inhibition", "Inhibition intra-couche", "Inhibición intra-capa",
                    "Hemmung in derselben Schicht", "Inibizione stesso strato", "同層抑制", "同层抑制",
                    "Inibição na mesma camada", "동일 층 억제", "Remming in dezelfde laag",
                    "Подавление в том же слое", "Hamowanie w tej samej warstwie"
                },
                ["CamSpektrafilmDirInterLayer"] = new[]
                {
                    "Interlayer Inhibition", "Inhibition inter-couche", "Inhibición entre capas",
                    "Zwischenschicht-Hemmung", "Inibizione interstrato", "層間抑制", "层间抑制",
                    "Inibição entre camadas", "층간 억제", "Tussenlaagse remming",
                    "Межслойное подавление", "Hamowanie międzywarstwowe"
                },
                ["CamSpektrafilmSpectralMethod"] = new[]
                {
                    "Spectral Upsampling Method", "Méthode de suréchantillonnage spectral",
                    "Método de sobremuestreo espectral", "Spektrale Hochskalierungsmethode",
                    "Metodo di sovracampionamento spettrale", "スペクトルアップサンプリング方式",
                    "光谱上采样方法", "Método de sobreamostragem espectral",
                    "스펙트럼 업샘플링 방식", "Spectrale upsamplingmethode",
                    "Метод спектрального апсемплинга", "Metoda nadpróbkowania spektralnego"
                },
                ["CamSpektrafilmSpectralWindow"] = new[]
                {
                    "Hanatos2025 Adaptation Window", "Fenêtre d'adaptation Hanatos2025",
                    "Ventana de adaptación Hanatos2025", "Hanatos2025-Anpassungsfenster",
                    "Finestra di adattamento Hanatos2025", "Hanatos2025 適応ウィンドウ",
                    "Hanatos2025 适应窗口", "Janela de adaptação Hanatos2025", "Hanatos2025 적응 창",
                    "Hanatos2025-aanpassingsvenster", "Окно адаптации Hanatos2025",
                    "Okno adaptacji Hanatos2025"
                },
                ["CamSpektrafilmSpectralSurface"] = new[]
                {
                    "Hanatos2025 Adaptation Surface", "Surface d'adaptation Hanatos2025",
                    "Superficie de adaptación Hanatos2025", "Hanatos2025-Anpassungsfläche",
                    "Superficie di adattamento Hanatos2025", "Hanatos2025 適応サーフェス",
                    "Hanatos2025 适应表面", "Superfície de adaptação Hanatos2025",
                    "Hanatos2025 적응 표면", "Hanatos2025-aanpassingsoppervlak",
                    "Поверхность адаптации Hanatos2025", "Powierzchnia adaptacji Hanatos2025"
                },
                ["CamSpektrafilmSpectralBlur"] = new[]
                {
                    "Spectral Gaussian Blur", "Flou gaussien spectral", "Desenfoque gaussiano espectral",
                    "Spektraler Gaußscher Weichzeichner", "Sfocatura gaussiana spettrale",
                    "スペクトルガウスぼかし", "光谱高斯模糊", "Desfoque gaussiano espectral",
                    "스펙트럼 가우시안 블러", "Spectrale Gaussische vervaging",
                    "Спектральное гауссово размытие", "Spektralne rozmycie Gaussa"
                },
                ["CamSpektrafilmInputGamut"] = new[]
                {
                    "Input Gamut Compression", "Compression du gamut d'entrée",
                    "Compresión de gama de entrada", "Eingangs-Gamut-Kompression",
                    "Compressione gamut ingresso", "入力色域圧縮", "输入色域压缩",
                    "Compressão de gama de entrada", "입력 색역 압축", "Ingangs-gamutcompressie",
                    "Сжатие входного охвата", "Kompresja gamutu wejściowego"
                },
                ["CamSpektrafilmGamutAlgorithm"] = new[]
                {
                    "Compression Algorithm", "Algorithme de compression", "Algoritmo de compresión",
                    "Kompressionsalgorithmus", "Algoritmo di compressione", "圧縮アルゴリズム",
                    "压缩算法", "Algoritmo de compressão", "압축 알고리즘", "Compressiealgoritme",
                    "Алгоритм сжатия", "Algorytm kompresji"
                },
                ["CamSpektrafilmGamutThreshold"] = new[]
                {
                    "Knee Threshold", "Seuil du coude", "Umbral de rodilla", "Knee-Schwelle",
                    "Soglia knee", "ニーしきい値", "拐点阈值", "Limiar do joelho", "니 임계값",
                    "Knee-drempel", "Порог излома", "Próg kolana"
                },
                ["CamSpektrafilmGamutLimit"] = new[]
                {
                    "Knee Limit", "Limite du coude", "Límite de rodilla", "Knee-Grenze",
                    "Limite knee", "ニー上限", "拐点上限", "Limite do joelho", "니 한계",
                    "Knee-limiet", "Предел излома", "Limit kolana"
                },
                ["CamSpektrafilmGamutPower"] = new[]
                {
                    "Knee Power", "Exposant du coude", "Potencia de rodilla", "Knee-Exponent",
                    "Potenza knee", "ニー強度", "拐点强度", "Potência do joelho", "니 파워",
                    "Knee-sterkte", "Степень излома", "Potęga kolana"
                },

                // Print
                ["CamSpektrafilmPrintCompensation"] = new[]
                {
                    "Automatic Print Compensation", "Compensation automatique du tirage",
                    "Compensación automática de copia", "Automatische Abzugskompensation",
                    "Compensazione automatica stampa", "プリント自動補正", "自动照片补偿",
                    "Compensação automática de impressão", "자동 인화 보정",
                    "Automatische afdrukcompensatie", "Автоматическая компенсация отпечатка",
                    "Automatyczna kompensacja odbitki"
                },
                ["CamSpektrafilmPrintNormalize"] = new[]
                {
                    "Normalize Print Exposure", "Normaliser l'exposition du tirage",
                    "Normalizar exposición de copia", "Abzugsbelichtung normalisieren",
                    "Normalizza esposizione stampa", "プリント露出を正規化", "标准化照片曝光",
                    "Normalizar exposição de impressão", "인화 노출 정규화",
                    "Afdrukbelichting normaliseren", "Нормализовать экспозицию отпечатка",
                    "Normalizuj ekspozycję odbitki"
                },
                ["CamSpektrafilmPrintExposure"] = new[]
                {
                    "Print Exposure", "Exposition du tirage", "Exposición de copia",
                    "Abzugsbelichtung", "Esposizione stampa", "プリント露出", "照片曝光",
                    "Exposição de impressão", "인화 노출", "Afdrukbelichting",
                    "Экспозиция отпечатка", "Ekspozycja odbitki"
                },
                ["CamSpektrafilmYellowShift"] = new[]
                {
                    "Yellow Filter Shift", "Décalage filtre jaune", "Desplazamiento filtro amarillo",
                    "Gelbfilter-Verschiebung", "Spostamento filtro giallo", "イエローフィルターシフト",
                    "黄色滤镜偏移", "Deslocamento do filtro amarelo", "노란색 필터 시프트",
                    "Geelfilter-verschuiving", "Сдвиг жёлтого фильтра", "Przesunięcie filtra żółtego"
                },
                ["CamSpektrafilmMagentaShift"] = new[]
                {
                    "Magenta Filter Shift", "Décalage filtre magenta",
                    "Desplazamiento filtro magenta", "Magentafilter-Verschiebung",
                    "Spostamento filtro magenta", "マゼンタフィルターシフト", "品红滤镜偏移",
                    "Deslocamento do filtro magenta", "마젠타 필터 시프트",
                    "Magentafilter-verschuiving", "Сдвиг пурпурного фильтра",
                    "Przesunięcie filtra magenta"
                },
                ["CamSpektrafilmPrintDyeOrder"] = new[]
                {
                    "Print Dye Channel Order", "Ordre des couches de colorant du tirage",
                    "Orden de capas de colorante de la copia", "Farbstoffkanal-Reihenfolge des Abzugs",
                    "Ordine canali coloranti stampa", "プリント色素チャンネル順", "照片染料通道顺序",
                    "Ordem dos canais de corante da impressão", "인화 염료 채널 순서",
                    "Kleurstofkanaalvolgorde van de afdruk", "Порядок каналов красителя отпечатка",
                    "Kolejność kanałów barwnika odbitki"
                },
                ["CamSpektrafilmPreflashExposure"] = new[]
                {
                    "Preflash Exposure", "Exposition au préflash", "Exposición de preflash",
                    "Vorblitzbelichtung", "Esposizione preflash", "プリフラッシュ露出", "预闪曝光",
                    "Exposição de pré-flash", "프리플래시 노출", "Voorflitsbelichting",
                    "Экспозиция предвспышки", "Ekspozycja przedbłysku"
                },
                ["CamSpektrafilmPrintChemistry"] = new[]
                {
                    "Adjust Print Density Curves", "Ajuster les courbes de densité du tirage",
                    "Ajustar curvas de densidad de copia", "Abzugsdichtekurven anpassen",
                    "Regola curve di densità stampa", "プリント濃度曲線を調整", "调整照片密度曲线",
                    "Ajustar curvas de densidade da impressão", "인화 농도 곡선 조정",
                    "Afdrukdichtheidscurven aanpassen", "Настроить кривые плотности отпечатка",
                    "Dostosuj krzywe gęstości odbitki"
                },
                ["CamSpektrafilmPrintGamma"] = new[]
                {
                    "Overall Gamma", "Gamma global", "Gamma global", "Gesamt-Gamma",
                    "Gamma complessivo", "全体ガンマ", "总体伽马", "Gama geral", "전체 감마",
                    "Algemene gamma", "Общая гамма", "Gamma ogólna"
                },
                ["CamSpektrafilmPrintGammaFast"] = new[]
                {
                    "Fast Sublayer Gamma", "Gamma de la sous-couche rapide",
                    "Gamma de subcapa rápida", "Gamma der schnellen Unterschicht",
                    "Gamma sottostrato rapido", "高速サブレイヤーガンマ", "快速子层伽马",
                    "Gama da subcamada rápida", "고속 서브레이어 감마", "Gamma van de snelle sublaag",
                    "Гамма быстрого подслоя", "Gamma szybkiej podwarstwy"
                },
                ["CamSpektrafilmPrintGammaSlow"] = new[]
                {
                    "Mid and Slow Sublayer Gamma", "Gamma des sous-couches moyenne et lente",
                    "Gamma de subcapas media y lenta", "Gamma der mittleren und langsamen Unterschicht",
                    "Gamma sottostrati medio e lento", "中間・低速サブレイヤーガンマ",
                    "中间与慢速子层伽马", "Gama das subcamadas média e lenta",
                    "중간 및 저속 서브레이어 감마", "Gamma van de middelste en langzame sublaag",
                    "Гамма среднего и медленного подслоёв", "Gamma średniej i wolnej podwarstwy"
                },
                ["CamSpektrafilmPrintGammaRed"] = new[]
                {
                    "Red Gamma", "Gamma rouge", "Gamma rojo", "Rot-Gamma", "Gamma rosso",
                    "赤ガンマ", "红色伽马", "Gama vermelho", "빨강 감마", "Roodgamma",
                    "Гамма красного", "Gamma czerwonego"
                },
                ["CamSpektrafilmPrintGammaGreen"] = new[]
                {
                    "Green Gamma", "Gamma vert", "Gamma verde", "Grün-Gamma", "Gamma verde",
                    "緑ガンマ", "绿色伽马", "Gama verde", "초록 감마", "Groengamma",
                    "Гамма зелёного", "Gamma zielonego"
                },
                ["CamSpektrafilmPrintGammaBlue"] = new[]
                {
                    "Blue Gamma", "Gamma bleu", "Gamma azul", "Blau-Gamma", "Gamma blu",
                    "青ガンマ", "蓝色伽马", "Gama azul", "파랑 감마", "Blauwgamma",
                    "Гамма синего", "Gamma niebieskiego"
                },
                ["CamSpektrafilmDeveloperExhaustion"] = new[]
                {
                    "Developer Exhaustion", "Épuisement du révélateur", "Agotamiento del revelador",
                    "Entwicklererschöpfung", "Esaurimento dello sviluppatore", "現像液疲労",
                    "显影液疲劳", "Esgotamento do revelador", "현상액 피로", "Ontwikkelaarsuitputting",
                    "Истощение проявителя", "Wyczerpanie wywoływacza"
                },

                // Scan
                ["CamSpektrafilmScanWhiteCorrection"] = new[]
                {
                    "Correct Scanner White Point", "Corriger le point blanc du scanner",
                    "Corregir punto blanco del escáner", "Weißpunkt des Scanners korrigieren",
                    "Correggi punto bianco scanner", "スキャナーホワイトポイント補正",
                    "校正扫描仪白点", "Corrigir ponto branco do scanner", "스캐너 화이트 포인트 보정",
                    "Witpunt van de scanner corrigeren", "Коррекция белой точки сканера",
                    "Korekta punktu bieli skanera"
                },
                ["CamSpektrafilmScanWhiteLevel"] = new[]
                {
                    "Target White Level", "Niveau de blanc cible", "Nivel de blanco objetivo",
                    "Ziel-Weißpegel", "Livello bianco target", "ターゲットホワイトレベル",
                    "目标白电平", "Nível de branco alvo", "목표 화이트 레벨", "Doelwitniveau",
                    "Целевой уровень белого", "Docelowy poziom bieli"
                },
                ["CamSpektrafilmScanBlackCorrection"] = new[]
                {
                    "Correct Scanner Black Point", "Corriger le point noir du scanner",
                    "Corregir punto negro del escáner", "Schwarzpunkt des Scanners korrigieren",
                    "Correggi punto nero scanner", "スキャナーブラックポイント補正",
                    "校正扫描仪黑点", "Corrigir ponto preto do scanner", "스캐너 블랙 포인트 보정",
                    "Zwartpunt van de scanner corrigeren", "Коррекция чёрной точки сканера",
                    "Korekta punktu czerni skanera"
                },
                ["CamSpektrafilmScanBlackLevel"] = new[]
                {
                    "Target Black Level", "Niveau de noir cible", "Nivel de negro objetivo",
                    "Ziel-Schwarzpegel", "Livello nero target", "ターゲットブラックレベル",
                    "目标黑电平", "Nível de preto alvo", "목표 블랙 레벨", "Doelzwartniveau",
                    "Целевой уровень чёрного", "Docelowy poziom czerni"
                },
                ["CamSpektrafilmOutputGamut"] = new[]
                {
                    "Output Gamut Compression", "Compression du gamut de sortie",
                    "Compresión de gama de salida", "Ausgangs-Gamut-Kompression",
                    "Compressione gamut uscita", "出力色域圧縮", "输出色域压缩",
                    "Compressão de gama de saída", "출력 색역 압축", "Uitgangs-gamutcompressie",
                    "Сжатие выходного охвата", "Kompresja gamutu wyjściowego"
                },

                // Choice labels. Algorithm names and colour-space acronyms are
                // technical identifiers and stay identical; only "Off" translates.
                ["CamSpektrafilmChoiceHanatos"] = new[]
                {
                    "Hanatos 2025", "Hanatos 2025", "Hanatos 2025", "Hanatos 2025", "Hanatos 2025",
                    "Hanatos 2025", "Hanatos 2025", "Hanatos 2025", "Hanatos 2025", "Hanatos 2025",
                    "Hanatos 2025", "Hanatos 2025"
                },
                ["CamSpektrafilmChoiceMallett"] = new[]
                {
                    "Mallett 2019", "Mallett 2019", "Mallett 2019", "Mallett 2019", "Mallett 2019",
                    "Mallett 2019", "Mallett 2019", "Mallett 2019", "Mallett 2019", "Mallett 2019",
                    "Mallett 2019", "Mallett 2019"
                },
                ["CamSpektrafilmChoiceGamutXy"] = new[]
                {
                    "CIE xy", "CIE xy", "CIE xy", "CIE xy", "CIE xy", "CIE xy",
                    "CIE xy", "CIE xy", "CIE xy", "CIE xy", "CIE xy", "CIE xy"
                },
                ["CamSpektrafilmChoiceGamutOklch"] = new[]
                {
                    "OKLCh", "OKLCh", "OKLCh", "OKLCh", "OKLCh", "OKLCh",
                    "OKLCh", "OKLCh", "OKLCh", "OKLCh", "OKLCh", "OKLCh"
                },
                ["CamSpektrafilmChoiceGamutCam16"] = new[]
                {
                    "CAM16-UCS", "CAM16-UCS", "CAM16-UCS", "CAM16-UCS", "CAM16-UCS", "CAM16-UCS",
                    "CAM16-UCS", "CAM16-UCS", "CAM16-UCS", "CAM16-UCS", "CAM16-UCS", "CAM16-UCS"
                },
                ["CamSpektrafilmChoiceGamutOff"] = new[]
                {
                    "Off", "Désactivé", "Desactivado", "Aus", "Spento", "オフ",
                    "关闭", "Desligado", "끔", "Uit", "Выкл.", "Wył."
                },
                ["CamSpektrafilmChoiceGamutAces"] = new[]
                {
                    "ACES RGC", "ACES RGC", "ACES RGC", "ACES RGC", "ACES RGC", "ACES RGC",
                    "ACES RGC", "ACES RGC", "ACES RGC", "ACES RGC", "ACES RGC", "ACES RGC"
                },
                ["CamSpektrafilmChoiceGamutOklrab"] = new[]
                {
                    "Oklrab", "Oklrab", "Oklrab", "Oklrab", "Oklrab", "Oklrab",
                    "Oklrab", "Oklrab", "Oklrab", "Oklrab", "Oklrab", "Oklrab"
                },
                ["CamSpektrafilmChoiceGamutJzazbz"] = new[]
                {
                    "JzAzBz", "JzAzBz", "JzAzBz", "JzAzBz", "JzAzBz", "JzAzBz",
                    "JzAzBz", "JzAzBz", "JzAzBz", "JzAzBz", "JzAzBz", "JzAzBz"
                }
            };

        private void RegisterSpektrafilmTranslations()
        {
            foreach (KeyValuePair<string, string[]> entry in SpektrafilmStrings)
            {
                string[] values = entry.Value;
                for (int i = 0; i < SpektrafilmLanguageOrder.Length && i < values.Length; i++)
                {
                    if (_translations.TryGetValue(
                            SpektrafilmLanguageOrder[i], out Dictionary<string, string>? dictionary))
                    {
                        dictionary[entry.Key] = values[i];
                    }
                }
            }
        }
    }
}
