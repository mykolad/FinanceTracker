import SwiftUI

/// How dates and amounts are written.
enum Words {
    private static func date(_ text: String) -> Date? { try? Date(text, strategy: .iso8601.year().month().day()) }
    private static var style: Date.FormatStyle { Date.FormatStyle(timeZone: .gmt) }

    static func day(_ text: String) -> String { date(text)?.formatted(style.weekday(.wide).day().month(.wide)) ?? text }
    static func shortDay(_ text: String) -> String { date(text)?.formatted(style.day().month(.wide)) ?? text }
    static func longDay(_ text: String) -> String { date(text)?.formatted(style.day().month(.wide).year()) ?? text }
    static func month(_ text: String, short: Bool = false) -> String { date(text + "-01")?.formatted(style.month(short ? .abbreviated : .wide).year()) ?? text }
    static func monthName(_ text: String) -> String { date(text + "-01")?.formatted(style.month(.abbreviated)) ?? text }

    /// "1 to 18 Dec".
    static func range(_ from: String, _ to: String) -> String {
        guard let first = date(from), let last = date(to) else { return "\(from) to \(to)" }
        let day = style.day().month(.abbreviated)
        if from == to { return first.formatted(day) }
        if from.prefix(4) != to.prefix(4) { return "\(first.formatted(day.year())) to \(last.formatted(day.year()))" }
        // Where the month is written first, "15 to Dec 23" would read wrong.
        let isDayFirst = last.formatted(day).first?.isNumber == true
        return "\(first.formatted(isDayFirst && from.prefix(7) == to.prefix(7) ? style.day() : day)) to \(last.formatted(day))"
    }

    static func amount(_ text: String, _ currency: String, signed: Bool = false) -> String {
        let style = Decimal.FormatStyle.Currency(code: currency)
        return (Decimal(string: text) ?? 0).formatted(signed ? style.sign(strategy: .always(showZero: false)) : style)
    }

    /// What was typed as an amount, with a comma or a dot. Nil for anything else, also for a third decimal.
    static func typed(_ text: String) -> Decimal? {
        let text = text.trimmingCharacters(in: .whitespaces).replacing(",", with: ".")
        guard text.wholeMatch(of: /[0-9]{1,9}(\.[0-9]{0,2})?/) != nil else { return nil }
        return Decimal(string: text, locale: Locale(identifier: "en_US_POSIX"))
    }

    static func stored(_ day: Date) -> String {
        let parts = Calendar(identifier: .gregorian).dateComponents([.year, .month, .day], from: day)
        return String(format: "%04d-%02d-%02d", parts.year!, parts.month!, parts.day!)
    }

    static func day(stored text: String) -> Date {
        let parts = text.split(separator: "-").compactMap { Int($0) }
        return Calendar(identifier: .gregorian).date(from: DateComponents(year: parts[0], month: parts[1], day: parts[2], hour: 12)) ?? .now
    }

    static func count(_ count: Int, _ one: String, _ many: String) -> String { count == 1 ? "1 \(one)" : "\(count.formatted()) \(many)" }
}

extension Color {
    static let decide = adaptive(0xFFF5D1, 0x352B0D)
    static let decideText = adaptive(0x7A5600, 0xFFD66B)
    static let moneyIn = adaptive(0x1B7A34, 0x55CE70)
    static let accent = adaptive(0x0962CE, 0x5AA9FF)
    static let mainButton = adaptive(0x0A66D6, 0x1670DF)

    #if os(macOS)
    static let page = Color(nsColor: .windowBackgroundColor)
    #else
    static let page = Color(uiColor: .systemGroupedBackground)
    #endif
    static let guess = adaptive(0xFFFFFF, 0x1C1C1E)
    static let guessEdge = adaptive(0xE8D28A, 0x6B5A24)

    private static func adaptive(_ light: UInt32, _ dark: UInt32) -> Color {
        #if os(macOS)
        Color(nsColor: NSColor(name: nil) { $0.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua ? NSColor(Color(hex: dark)) : NSColor(Color(hex: light)) })
        #else
        Color(uiColor: UIColor { $0.userInterfaceStyle == .dark ? UIColor(Color(hex: dark)) : UIColor(Color(hex: light)) })
        #endif
    }

    private init(hex: UInt32) {
        self.init(red: Double(hex >> 16 & 0xFF) / 255, green: Double(hex >> 8 & 0xFF) / 255, blue: Double(hex & 0xFF) / 255)
    }
}

/// A category's icon: the symbol that is closest to what the Windows app draws, or the emoji the user chose.
struct CategoryIcon: View {
    let name: String

    var body: some View {
        if name.unicodeScalars.contains(where: { $0.value > 0x2000 }) {
            Text(name)
        } else {
            Image(systemName: Self.symbols[name] ?? "tag")
        }
    }

    static let symbols = [
        "Tag": "tag", "Home": "house", "Key": "key", "House and garden": "house.lodge", "Row of houses": "building.2", "Lightning": "bolt", "Thermometer": "thermometer.medium", "Flame": "flame",
        "Drop": "drop", "Bin": "trash", "Wi-Fi": "wifi", "Light bulb": "lightbulb", "Tools": "wrench.and.screwdriver", "Wrench": "wrench.adjustable", "Ruler": "ruler", "Leaf": "leaf", "Bell": "bell",
        "Shield": "shield", "Lock": "lock", "Car": "car", "Car from the side": "car.side", "Fuel pump": "fuelpump", "Parking sign": "parkingsign", "Bus": "bus", "Train": "tram", "Taxi": "car.top.radiowaves.front",
        "Plane": "airplane", "Globe": "globe", "Bed": "bed.double", "Umbrella": "umbrella", "Camera": "camera", "Walking": "figure.walk", "Shopping cart": "cart", "Shopping bag": "bag", "Bag with handles": "bag",
        "Shop": "storefront", "Box": "shippingbox", "Pizza": "fork.knife", "Knife and fork": "fork.knife", "Cup": "cup.and.saucer", "Takeaway box": "takeoutbag.and.cup.and.straw", "Heartbeat": "heart.text.square",
        "Heart": "heart", "Star": "star", "Scissors and comb": "scissors", "Scissors": "scissors", "Medicine bottle": "cross.vial", "Pill": "pills", "Parent and child": "figure.and.child.holdinghands",
        "Teddy bear": "teddybear", "Football": "soccerball", "Graduation cap": "graduationcap", "Book": "book", "Books": "books.vertical", "Music": "music.note", "Film": "film", "Ticket": "ticket",
        "Game controller": "gamecontroller", "Bicycle": "bicycle", "Tennis racket and ball": "tennis.racket", "Gift box": "gift", "Present": "gift", "Calendar": "calendar", "Apps": "square.grid.2x2", "Screen": "tv",
        "Cloud": "cloud", "Phone": "iphone", "Laptop": "laptopcomputer", "T-shirt": "tshirt", "Lamp": "lamp.table", "Person": "person", "People": "person.2", "Bank": "building.columns", "Card": "creditcard",
        "Percent": "percent", "Calculator": "plus.forwardslash.minus", "Briefcase": "briefcase", "Money bag": "banknote", "Two banknotes": "banknote", "Undo": "arrow.uturn.backward", "Rising line": "chart.line.uptrend.xyaxis",
        "Rising line in a chart": "chart.xyaxis.line", "Clock": "clock", "Piggy bank": "dollarsign.bank.building", "Jar with coins": "eurosign.circle", "Two arrows": "arrow.left.arrow.right",
        "From one person to another": "person.line.dotted.person",
    ]
}

/// A guess or an answer in a row that waits for the user.
struct GuessStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .padding(.horizontal, 14).frame(minHeight: 36)
            .background(Color.guess, in: .capsule)
            .overlay { Capsule().strokeBorder(Color.guessEdge) }
            .opacity(configuration.isPressed ? 0.6 : 1)
            .contentShape(.capsule).hoverEffect()
    }
}

#if os(macOS)
extension View { func hoverEffect() -> some View { self } }
#endif

/// Weak, medium or strong, without a percentage that would look more exact than it is.
struct StrengthBars: View {
    let strength: Int

    var body: some View {
        HStack(alignment: .bottom, spacing: 2) {
            ForEach(1...3, id: \.self) { bar in
                RoundedRectangle(cornerRadius: 1).frame(width: 3, height: 3 + CGFloat(bar) * 3).opacity(bar <= strength ? 0.8 : 0.25)
            }
        }
        .accessibilityElement()
        .accessibilityLabel(["weak", "weak", "medium", "strong"][min(max(strength, 0), 3)])
    }
}

extension AppState.Tag {
    var symbol: String { Self.symbol(id) }
    static func symbol(_ id: String) -> String { id == "partner" ? "person.crop.circle" : id == "Private" ? "person" : "person.2" }
}
