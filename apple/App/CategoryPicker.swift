import SwiftUI

struct CategoryPicker: View {
    @Environment(Ledger.self) private var ledger
    @State private var categories: Categories?
    @State private var search = ""
    @State private var isAdding = false
    /// What it is for, or nil for several or for something new.
    let payment: Payment?
    var canAdd = true
    var selected: String?
    let pick: (CategoryChoice) -> Void

    var body: some View {
        NavigationStack {
            List {
                if let categories {
                    if search.isEmpty {
                        if !categories.guesses.isEmpty { Section("Best guesses") { ForEach(categories.guesses) { choice($0) } } }
                        if !categories.recent.isEmpty { Section("Recently used") { ForEach(categories.recent) { choice($0) } } }
                        ForEach(sections(categories), id: \.self) { section in
                            Section(section) {
                                ForEach(categories.groups.filter { $0.section == section }) { group in
                                    NavigationLink(value: group) { Label { Text(group.name) } icon: { CategoryIcon(name: group.icon).foregroundStyle(Color.secondary) } }
                                }
                            }
                        }
                    } else {
                        ForEach(found(categories)) { choice($0) }
                    }
                    if canAdd {
                        Section {
                            Button(search.isEmpty ? "New category…" : "New category “\(search)”…", systemImage: "plus") { isAdding = true }
                                #if os(macOS)
                                .buttonStyle(.plain).foregroundStyle(Color.accent)
                                #endif
                        }
                    }
                }
            }
            .overlay { if !canAdd, let categories, !search.isEmpty, found(categories).isEmpty { ContentUnavailableView.search(text: search) } }
            #if os(macOS)
            // In a popover on a Mac, a title and .searchable end up in the window's own toolbar.
            .safeAreaInset(edge: .top) {
                TextField("Search categories", text: $search).textFieldStyle(.roundedBorder).padding([.horizontal, .top], 12).onSubmit { fileFirst() }
            }
            #else
            .searchable(text: $search, prompt: "Search categories")
            .onSubmit(of: .search) { fileFirst() }
            .navigationTitle("Category")
            #endif
            .navigationDestination(for: Categories.Group.self) { group in
                List(group.categories) { choice($0) }
                    #if !os(macOS)
                    .navigationTitle(group.name)
                    #endif
            }
            #if !os(macOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
        }
        #if os(macOS)
        .frame(minWidth: 380, minHeight: 576)
        #else
        // No least height: with the keyboard open in landscape there is less room, and the search box would end up above the window.
        .frame(minWidth: 380, idealWidth: 380, idealHeight: 576)
        #endif
        .sheet(isPresented: $isAdding) {
            NewCategorySheet(name: search.trimmingCharacters(in: .whitespaces), under: categories?.groups.first { $0.id == guessedGroup }) { pick($0) }.presentationSizing(.form)
        }
        .task { categories = await ledger.categories(for: payment) }
    }

    // Beside what is thought of already.
    private var guessedGroup: String? {
        let near = selected ?? payment?.categoryId ?? categories?.guesses.first?.id
        return categories?.groups.first { $0.categories.contains { $0.id == near } }?.id
    }

    private func sections(_ categories: Categories) -> [String] {
        categories.groups.map(\.section).reduce(into: []) { if !$0.contains($1) { $0.append($1) } }
    }

    private func found(_ categories: Categories) -> [CategoryChoice] {
        let all = categories.groups.flatMap(\.categories).filter { $0.name.localizedStandardContains(search) || $0.group.localizedStandardContains(search) }
        return all.filter { $0.name.localizedStandardContains(search) } + all.filter { !$0.name.localizedStandardContains(search) }
    }

    private func fileFirst() {
        if let first = categories.map(found)?.first { pick(first) }
    }

    private func choice(_ choice: CategoryChoice) -> some View {
        Button { pick(choice) } label: {
            HStack(spacing: 12) {
                CategoryIcon(name: choice.icon).frame(width: 26).foregroundStyle(Color.secondary)
                HStack(spacing: 4) {
                    if !choice.group.isEmpty { Text(choice.group + " ›").foregroundStyle(Color.secondary) }
                    Text(choice.name).foregroundStyle(Color.primary)
                }
                .lineLimit(1)
                Spacer()
                if choice.strength > 0 { StrengthBars(strength: choice.strength).foregroundStyle(Color.secondary) }
                if choice.id == (selected ?? payment?.categoryId) { Image(systemName: "checkmark").foregroundStyle(Color.accent) }
            }
            .contentShape(.rect)
        }
        #if os(macOS)
        .buttonStyle(.plain)
        #endif
    }

}
