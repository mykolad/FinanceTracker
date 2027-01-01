import SwiftUI

/// The tree that payments are filed in. The C# code (CategoriesPage.cs) changes it.
struct CategoriesPage: View {
    enum Dialog: Identifiable {
        case add(under: String?), rename(CategoryTree.Node), merge(CategoryTree.Node), delete(CategoryTree.Node), icon(CategoryTree.Node), payments(CategoryTree.Node)
        var id: String {
            switch self {
            case .add(let under): "add \(under ?? "")"
            case .rename(let node): "rename \(node.id)"
            case .merge(let node): "merge \(node.id)"
            case .delete(let node): "delete \(node.id)"
            case .icon(let node): "icon \(node.id)"
            case .payments(let node): "payments \(node.id)"
            }
        }
    }

    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @State private var tree: CategoryTree?
    @State private var opened: Set<String> = []
    @State private var selected: String?
    @State private var wanted: String?
    @State private var hasJumped = false
    @State private var dialog: Dialog?

    var body: some View {
        ScrollViewReader { reader in
            List {
                ForEach(tree?.sections ?? []) { section in
                    Section(section.name) {
                        ForEach(section.categories) { group in
                            row(group, isInner: false)
                            if opened.contains(group.id) { ForEach(group.children) { row($0, isInner: true) } }
                        }
                    }
                }
            }
            .movesTitle()
            // Only for one that another page opens, and once the details have taken their room: moving both at a time leaves the rows cut off.
            .task(id: wanted) {
                guard let wanted, (try? await Task.sleep(for: .milliseconds(600))) != nil else { return }
                // A list that is moved like this leaves a large title standing over its rows.
                hasJumped = true
                reader.scrollTo(wanted, anchor: .center)
                self.wanted = nil
            }
        }
        .navigationTitle("Categories").largeTitle(!hasJumped)
        .navigationSubtitle("You can also add one in any category list")
        .toolbar {
            ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) }
            ToolbarItem(placement: .primaryAction) { Button("New category", systemImage: "plus") { dialog = .add(under: nil) } }
        }
        .sheet(item: Binding { isWide || selected == nil ? dialog : nil } set: { dialog = $0 }) { sheet($0) }
        .inspector(isPresented: Binding { isWide && node != nil } set: { if !$0, isWide { selected = nil } }) { details.inspectorColumnWidth(336) }
        // After the inspector, as that has a white background of its own behind the title.
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .sheet(isPresented: Binding { !isWide && node != nil } set: { if !$0, !isWide { selected = nil } }) {
            details.presentationDetents([.medium, .large]).sheet(item: Binding { isWide ? nil : dialog } set: { dialog = $0 }) { sheet($0) }
        }
        .task(id: ledger.version) { tree = await ledger.categoryTree() ?? tree; take() }
        .onChange(of: ledger.opening) { take() }
        #if TRIAL
        .task {
            tree = await ledger.categoryTree()
            let all = tree?.sections.flatMap(\.categories) ?? []
            if let name = SelfCheck.word(after: "--node") { show(all.flatMap { [$0] + $0.children }.first { $0.name == name }?.id) }
            if let name = SelfCheck.word(after: "--unfold") { opened = Set(all.filter { $0.name == name }.map(\.id)) }
            if SelfCheck.has("--new") { dialog = .add(under: all.first { $0.name == "Leisure" }?.id) }
            if SelfCheck.has("--delete"), let node { dialog = .delete(node) }
        }
        #endif
    }

    private func take() {
        guard tree != nil, case .category(let id) = ledger.opening else { return }
        ledger.opening = nil
        show(id)
    }

    private func show(_ id: String?) {
        if let group = groups.first(where: { $0.children.contains { $0.id == id } }) { opened.insert(group.id) }
        (selected, wanted) = (id, id)
    }

    private var groups: [CategoryTree.Node] { tree?.sections.flatMap(\.categories) ?? [] }
    private var node: CategoryTree.Node? { selected.flatMap { id in groups.lazy.flatMap { [$0] + $0.children }.first { $0.id == id } } }
    private func group(of node: CategoryTree.Node) -> CategoryTree.Node? { groups.first { $0.children.contains { $0.id == node.id } } }

    private func row(_ node: CategoryTree.Node, isInner: Bool) -> some View {
        HStack(spacing: 0) {
            Button { selected = node.id } label: {
                HStack(spacing: 14) {
                    if isInner { Color.clear.frame(width: 26, height: 1) } else { CategoryIcon(name: node.icon).foregroundStyle(.secondary).frame(width: 26) }
                    Text(node.name).lineLimit(1)
                    Spacer(minLength: 12)
                    if let usual = node.usual { TagMark(id: usual, name: usual) }
                    Text(Words.count(node.payments, "payment", "payments")).foregroundStyle(.secondary).monospacedDigit().frame(minWidth: 110, alignment: .trailing)
                }
                .frame(minHeight: 28).contentShape(.rect)
            }
            .buttonStyle(.plain)
            let isOpen = opened.contains(node.id)
            Button(isOpen ? "Hide its subcategories" : "Show its subcategories") { withAnimation(.snappy) { if isOpen { opened.remove(node.id) } else { opened.insert(node.id) } } }
                .labelStyle(.iconOnly).buttonStyle(ArrowStyle(isOpen: isOpen)).opacity(node.children.isEmpty ? 0 : 1).disabled(node.children.isEmpty).accessibilityHidden(node.children.isEmpty)
        }
        .id(node.id)
        .listRowBackground(node.id == selected ? Color.accent.opacity(0.18) : nil)
        .contextMenu { if node.canChange { menu(node) } }
    }

    /// The arrow alone, large enough for a finger.
    private struct ArrowStyle: ButtonStyle {
        let isOpen: Bool
        func makeBody(configuration: Configuration) -> some View { Chevron(isOpen: isOpen).frame(width: 40, height: 36).contentShape(.rect).hoverEffect() }
    }

    @ViewBuilder private func menu(_ node: CategoryTree.Node) -> some View {
        if node.isGroup { Button("Add a subcategory…", systemImage: "plus") { dialog = .add(under: node.id) } }
        Button("Rename…", systemImage: "pencil") { dialog = .rename(node) }
        Button("Icon…", systemImage: "star.square") { dialog = .icon(node) }
        Button("Merge into…", systemImage: "arrow.triangle.merge") { dialog = .merge(node) }
        Button("Delete…", systemImage: "trash", role: .destructive) { dialog = .delete(node) }
    }

    @ViewBuilder private var details: some View {
        if let node {
            Form {
                Section {
                    VStack(alignment: .leading, spacing: 4) {
                        HStack(alignment: .firstTextBaseline) {
                            Text(node.name).font(.title3.bold())
                            Spacer()
                            Button("Close", systemImage: "xmark") { selected = nil }.labelStyle(.iconOnly).buttonStyle(.borderless).foregroundStyle(Color.secondary).keyboardShortcut(.cancelAction)
                        }
                        if let group = group(of: node) { Text("In \(group.name)").foregroundStyle(.secondary) }
                    }
                    .listRowBackground(Color.clear).listRowInsets(EdgeInsets(top: 0, leading: 16, bottom: 0, trailing: 16))
                }
                Group {
                Section {
                    opens(Words.count(node.payments, "payment", "payments"), isEmpty: node.payments == 0) { dialog = .payments(node) }
                    opens(Words.count(node.rules, "rule", "rules"), isEmpty: node.rules == 0) { ledger.open(.rules(node.name), on: .rules) }
                }
                if let usual = node.usual {
                    Section {
                        Picker("Usually", selection: Binding { usual } set: { tag in Task { await ledger.set(usual: tag, of: node.id) } }) {
                            Label("Shared", systemImage: AppState.Tag.symbol("Shared")).tag("Shared")
                            Label("Private", systemImage: AppState.Tag.symbol("Private")).tag("Private")
                        }
                        .pickerStyle(.segmented).labelsHidden()
                    } header: { Text("Usually") } footer: {
                        Text(usual == "Mixed" ? "Its subcategories differ. Choosing one sets it for all of them." : "Payments start this way, also those you have. The ones you tagged yourself stay as they are.")
                    }
                }
                if node.canChange {
                    Section {
                        if node.isGroup { Button("Add a subcategory…") { dialog = .add(under: node.id) } }
                        Button("Rename…") { dialog = .rename(node) }
                        Button("Icon…") { dialog = .icon(node) }
                        Button("Merge into…") { dialog = .merge(node) }
                        Button("Delete…") { dialog = .delete(node) }
                    }
                }
                }
                .listRowBackground(Color.card)
            }
            .formStyle(.grouped).besideList().id(node.id)
        }
    }

    private func opens(_ text: String, isEmpty: Bool, _ run: @escaping () -> Void) -> some View {
        Button(action: run) { HStack { Text(text).foregroundStyle(isEmpty ? Color.secondary : .primary); Spacer(); if !isEmpty { Chevron() } }.contentShape(.rect) }.buttonStyle(.plain).disabled(isEmpty)
    }

    @ViewBuilder private func sheet(_ dialog: Dialog) -> some View {
        Group {
            switch dialog {
            case .add(let under): NewCategorySheet(name: "", under: ledger.groups.first { $0.id == under }) { show($0.id) }
            case .rename(let node): RenameSheet(node: node, under: group(of: node)?.id ?? tree?.sections.first { $0.categories.contains { $0.id == node.id } }?.id ?? "")
            case .merge(let node): MergeSheet(node: node) { selected = nil }
            case .delete(let node): DeleteSheet(node: node) { selected = nil }
            case .icon(let node): SheetFrame(title: "Icon", action: nil, isReady: true, run: { true }) { IconChoice(node: node) }
            case .payments(let node): PaymentListSheet(what: "category \(node.id)", title: node.name)
            }
        }
        .presentationSizing(.form)
    }
}

/// Also from every list of categories.
struct NewCategorySheet: View {
    @Environment(Ledger.self) private var ledger
    @State var name: String
    let under: Categories.Group?
    let added: (CategoryChoice) -> Void

    @State private var place = ""
    @State private var usual = "Shared"
    @State private var icon: String?
    @State private var problem: String?
    @FocusState private var isNaming: Bool

    private static let sections = ["spending", "income", "investments"]
    private var isAlone: Bool { Self.sections.contains(place) }
    private var groups: [Categories.Group] { ledger.groups.filter { $0.section != "Transfers" } }
    private var hasTag: Bool { !ledger.state.tags.isEmpty && (isAlone ? place != "investments" : groups.first { $0.id == place }?.section != "Investments") }

    private struct Asked: Equatable { let name, place: String }

    var body: some View {
        SheetFrame(title: isAlone ? "New category" : "New subcategory", action: "Add", isReady: !name.trimmingCharacters(in: .whitespaces).isEmpty && problem == nil, run: add) {
            Section {
                LabeledContent("Name") { TextField("Name", text: $name, prompt: Text("Such as Pets")).labelsHidden().multilineTextAlignment(.trailing).focused($isNaming) }
                Picker("Under", selection: $place) {
                    Section("On its own") { ForEach(Self.sections, id: \.self) { Text("Its own, in \($0.capitalized)").tag($0) } }
                    Section("Under") { ForEach(groups) { Text($0.name).tag($0.id) } }
                }
            } footer: { if let problem, !name.isEmpty { Text(problem).foregroundStyle(.red) } else if isAlone { Text("It gets a first subcategory, Other.") } }
            if hasTag {
                Section {
                    Picker("Usually", selection: $usual) {
                        Label("Shared", systemImage: AppState.Tag.symbol("Shared")).tag("Shared")
                        Label("Private", systemImage: AppState.Tag.symbol("Private")).tag("Private")
                    }
                    .pickerStyle(.segmented).labelsHidden()
                } header: { Text("Usually") } footer: { Text("You can change the tag of any single payment.") }
            }
            if isAlone { Section("Icon") { IconGrid(chosen: icon) { icon = $0 } } }
        }
        .onAppear {
            if place.isEmpty { place = under?.id ?? "spending" }
            isNaming = true
        }
        .task(id: place) { if let tag = await ledger.usual(of: place) { usual = tag } }
        .task(id: Asked(name: name, place: place)) { problem = await ledger.problem(withName: name, under: place, of: nil) }
    }

    private func add() async -> Bool {
        guard let id = await ledger.add(CategoryWish(name: name.trimmingCharacters(in: .whitespaces), under: place, usual: hasTag ? usual : nil, icon: isAlone ? icon : nil)) else { return false }
        let group = ledger.groups.first { $0.categories.contains { $0.id == id } }
        added(group?.categories.first { $0.id == id } ?? CategoryChoice(id: id, group: "", name: name, icon: "", strength: 0))
        return true
    }
}

private struct RenameSheet: View {
    @Environment(Ledger.self) private var ledger
    let node: CategoryTree.Node
    let under: String
    @State private var name = ""
    @State private var problem: String?
    @FocusState private var isNaming: Bool

    var body: some View {
        SheetFrame(title: "Rename \(node.name)", action: "Rename", isReady: !name.isEmpty && problem == nil, run: { await ledger.rename(category: node.id, to: name) }) {
            Section { TextField("Name", text: $name).labelsHidden().focused($isNaming) } footer: { if let problem, !name.isEmpty { Text(problem).foregroundStyle(.red) } }
        }
        .onAppear { (name, isNaming) = (node.name, true) }
        .task(id: name) { problem = await ledger.problem(withName: name, under: under, of: node.id) }
    }
}

private struct MergeSheet: View {
    @Environment(Ledger.self) private var ledger
    let node: CategoryTree.Node
    let done: () -> Void
    @State private var choices: CategoryHomes?
    @State private var target = ""

    var body: some View {
        SheetFrame(title: "Merge \(node.name)", action: "Merge", isReady: !target.isEmpty, run: merge) {
            Section {
                Picker("Into", selection: $target) { Text("Choose").tag(""); ForEach(choices?.mergeInto ?? []) { Text($0.path).tag($0.id) } }
            } footer: { if let choices { Text("Its \(Words.count(choices.payments, "payment", "payments")) and \(Words.count(choices.rules, "rule", "rules")) go there. Then \(node.name) is gone.") } }
        }
        .task { choices = await ledger.homes(for: node.id) }
    }

    private func merge() async -> Bool {
        guard await ledger.merge(category: node.id, into: target) else { return false }
        done()
        return true
    }
}

private struct DeleteSheet: View {
    @Environment(Ledger.self) private var ledger
    let node: CategoryTree.Node
    let done: () -> Void
    @State private var choices: CategoryHomes?
    @State private var home = ""
    @State private var keepsRules = true

    private var homeName: String { choices?.homes.first { $0.id == home }?.name ?? "" }

    var body: some View {
        SheetFrame(title: "Delete \(node.name)", action: "Delete", isReady: choices != nil, run: delete) {
            if let choices {
                Section {
                    if choices.payments > 0 || choices.rules > 0 {
                        Picker(choices.payments == 0 ? "Its rules file into" : choices.payments == 1 ? "Its payment goes to" : "Its \(choices.payments.formatted()) payments go to", selection: $home) {
                            ForEach(choices.homes) { Text($0.path).tag($0.id) }
                            Text("No category").tag("")
                        }
                    }
                    if choices.rules > 0, !home.isEmpty {
                        Toggle(isOn: $keepsRules) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(choices.rules == 1 ? "Keep its rule" : "Keep its \(choices.rules.formatted()) rules")
                                Text("\(choices.rules == 1 ? "It then files" : "They then file") into \(homeName).").font(.subheadline).foregroundStyle(.secondary)
                            }
                        }
                    }
                } footer: { Text(home.isEmpty && choices.payments + choices.rules > 0 ? "Its payments go back to review, and its rules are deleted." : "Then \(node.name) is gone.") }
            }
        }
        .task {
            let found = await ledger.homes(for: node.id)
            home = found?.homes.first?.id ?? ""
            choices = found
        }
    }

    private func delete() async -> Bool {
        guard await ledger.delete(category: node.id, home: home.isEmpty ? nil : home, keepsRules: keepsRules) else { return false }
        done()
        return true
    }
}

/// Counts at once, as everything in the details.
private struct IconChoice: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(Ledger.self) private var ledger
    let node: CategoryTree.Node

    var body: some View {
        Section { IconGrid(chosen: node.icon) { icon in dismiss(); Task { await ledger.set(icon: icon, of: node.id) } } }
        Section { Button("Use the usual one") { dismiss(); Task { await ledger.set(icon: nil, of: node.id) } } }
    }
}

struct IconGrid: View {
    let chosen: String?
    let pick: (String) -> Void

    // Several of the Windows app's drawings have one symbol here.
    private static let names = Dictionary(grouping: CategoryIcon.symbols.keys, by: { CategoryIcon.symbols[$0]! }).values.compactMap { $0.min() }.sorted()

    var body: some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 48), spacing: 8)], spacing: 8) {
            ForEach(Self.names, id: \.self) { name in
                let isChosen = chosen.map { CategoryIcon.symbols[$0] == CategoryIcon.symbols[name] } ?? false
                Button { pick(name) } label: {
                    CategoryIcon(name: name).font(.title3).frame(width: 44, height: 44).background(isChosen ? Color.accent.opacity(0.18) : .clear, in: .rect(cornerRadius: 10)).contentShape(.rect)
                }
                .buttonStyle(.plain).foregroundStyle(isChosen ? Color.accent : .primary).accessibilityLabel(name).accessibilityAddTraits(isChosen ? .isSelected : [])
            }
        }
        .padding(.vertical, 4)
    }
}

extension CategoryChoice { var path: String { group.isEmpty ? name : "\(group) › \(name)" } }

extension Ledger {
    func categoryTree() async -> CategoryTree? {
        var tree: CategoryTree?
        await attempt { tree = try await Core.shared.ask(Question("tree"), as: CategoryTree.self) }
        return tree
    }

    func homes(for id: String) async -> CategoryHomes? {
        var homes: CategoryHomes?
        await attempt { homes = try await Core.shared.ask(Question("treeChoices", id: id), as: CategoryHomes.self) }
        return homes
    }

    /// What the category that a new one goes under usually is.
    func usual(of id: String) async -> String? {
        let tree = try? await Core.shared.ask(Question("tree"), as: CategoryTree.self)
        let usual = tree?.sections.flatMap(\.categories).first { $0.id == id }?.usual
        return usual == "Mixed" ? nil : usual
    }

    func problem(withName name: String, under: String, of id: String?) async -> String? {
        struct Answer: Decodable { let problem: String? }
        var question = Question("categoryNameProblem", id: id, category: under)
        question.name = name
        return try? await Core.shared.ask(question, as: Answer.self).problem
    }

    /// The subcategory that a payment can be filed under.
    func add(_ wish: CategoryWish) async -> String? {
        struct Answer: Decodable { let id: String }
        var question = Question("addCategory"), id: String?
        question.node = wish
        await attempt {
            id = try await Core.shared.ask(question, as: Answer.self).id
            try await self.reload()
        }
        return id
    }

    func rename(category id: String, to name: String) async -> Bool {
        var question = Question("renameCategory", id: id)
        question.name = name
        return await change(question)
    }

    func set(icon: String?, of id: String) async {
        var question = Question("setCategoryIcon", id: id)
        question.name = icon
        await change(question)
    }

    func set(usual tag: String, of id: String) async { await change(Question("setUsualTag", id: id, tag: tag)) }
    func merge(category id: String, into target: String) async -> Bool { await change(Question("mergeCategory", id: id, category: target)) }
    func delete(category id: String, home: String?, keepsRules: Bool) async -> Bool { await change(Question("deleteCategory", id: id, category: home, yes: keepsRules)) }
}
