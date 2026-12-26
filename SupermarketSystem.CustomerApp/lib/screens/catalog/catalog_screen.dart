import 'dart:async';
import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import '../../models/category.dart';
import '../../models/product.dart';
import '../../providers/branch_provider.dart';
import '../../services/catalog_service.dart';
import '../../theme/app_theme.dart';
import '../../widgets/app_widgets.dart';
import '../../widgets/product_card.dart';
import '../auth/branch_select_screen.dart';

class CatalogScreen extends StatefulWidget {
  const CatalogScreen({super.key});

  @override
  State<CatalogScreen> createState() => _CatalogScreenState();
}

class _CatalogScreenState extends State<CatalogScreen> {
  final _searchController = TextEditingController();
  final _scrollController = ScrollController();
  Timer? _searchDebounce;

  List<ProductCategory> _categories = [];
  String? _selectedCategoryId;

  final List<Product> _products = [];
  int _nextPage = 1;
  int _totalPages = 1;
  bool _loading = false;
  String? _error;

  /// رقم آخر طلب: رد بحث قديم وصل متأخر ما بيكتب فوق نتيجة البحث الجديد.
  int _requestId = 0;

  @override
  void initState() {
    super.initState();
    _scrollController.addListener(_onScroll);
    _loadCategories();
    _loadPage(reset: true);
  }

  @override
  void dispose() {
    _searchDebounce?.cancel();
    _searchController.dispose();
    _scrollController.dispose();
    super.dispose();
  }

  void _onScroll() {
    if (_scrollController.position.pixels >= _scrollController.position.maxScrollExtent - 300 && !_loading && _error == null && _nextPage <= _totalPages) {
      _loadPage();
    }
  }

  Future<void> _loadCategories() async {
    final branchId = context.read<BranchProvider>().branchId;
    if (branchId == null) return;
    try {
      final categories = await CatalogService.instance.getCategories(branchId);
      if (mounted) setState(() => _categories = categories);
    } catch (_) {
      // فشل تحميل التصنيفات ما يوقف تصفّح المنتجات - يبقى الفلتر مخفي بس.
    }
  }

  Future<void> _loadPage({bool reset = false}) async {
    final branchId = context.read<BranchProvider>().branchId;
    if (branchId == null) return;

    final requestId = ++_requestId;
    final search = _searchController.text.trim();
    setState(() {
      _loading = true;
      _error = null;
      if (reset) {
        _products.clear();
        _nextPage = 1;
        _totalPages = 1;
      }
    });

    try {
      final page = await CatalogService.instance.getProducts(
        branchId: branchId,
        categoryId: _selectedCategoryId,
        search: search.isEmpty ? null : search,
        pageNumber: _nextPage,
      );
      if (!mounted || requestId != _requestId) return;
      setState(() {
        _products.addAll(page.items);
        _totalPages = page.totalPages;
        _nextPage++;
        _loading = false;
      });
    } catch (e) {
      if (!mounted || requestId != _requestId) return;
      setState(() {
        _error = errorText(e, 'تعذّر تحميل المنتجات.');
        _loading = false;
      });
    }
  }

  void _onSearchChanged(String _) {
    setState(() {}); // زر المسح
    _searchDebounce?.cancel();
    _searchDebounce = Timer(const Duration(milliseconds: 400), () => _loadPage(reset: true));
  }

  void _clearSearch() {
    _searchDebounce?.cancel();
    _searchController.clear();
    _loadPage(reset: true);
  }

  void _onCategorySelected(String? categoryId) {
    _selectedCategoryId = categoryId;
    _loadPage(reset: true);
  }

  Future<void> _refresh() async {
    await Future.wait([_loadCategories(), _loadPage(reset: true)]);
  }

  @override
  Widget build(BuildContext context) {
    final branchName = context.watch<BranchProvider>().branchName;

    return Scaffold(
      appBar: AppBar(
        titleSpacing: 16,
        title: InkWell(
          borderRadius: BorderRadius.circular(10),
          onTap: () => Navigator.of(context).push(MaterialPageRoute(builder: (_) => const BranchSelectScreen())),
          child: Padding(
            padding: const EdgeInsets.symmetric(vertical: 4),
            child: Row(mainAxisSize: MainAxisSize.min, children: [
              const Icon(Icons.storefront, color: AppColors.accent, size: 22),
              const SizedBox(width: 8),
              Flexible(child: Text(branchName ?? 'المتجر', overflow: TextOverflow.ellipsis)),
              const Icon(Icons.expand_more, color: AppColors.ink2),
            ]),
          ),
        ),
      ),
      body: Column(
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 4, 16, 12),
            child: TextField(
              controller: _searchController,
              onChanged: _onSearchChanged,
              textInputAction: TextInputAction.search,
              decoration: InputDecoration(
                hintText: 'شو بدك اليوم؟',
                prefixIcon: const Icon(Icons.search),
                suffixIcon: _searchController.text.isEmpty ? null : IconButton(tooltip: 'مسح البحث', icon: const Icon(Icons.close), onPressed: _clearSearch),
              ),
            ),
          ),
          if (_categories.isNotEmpty)
            SizedBox(
              height: 48,
              child: ListView.separated(
                scrollDirection: Axis.horizontal,
                padding: const EdgeInsets.symmetric(horizontal: 16),
                itemCount: _categories.length + 1,
                separatorBuilder: (_, __) => const SizedBox(width: 8),
                itemBuilder: (context, i) {
                  final id = i == 0 ? null : _categories[i - 1].id;
                  final selected = _selectedCategoryId == id;
                  return ChoiceChip(
                    label: Text(i == 0 ? 'الكل' : _categories[i - 1].name),
                    labelStyle: TextStyle(
                        fontFamily: 'NotoSansArabic', color: selected ? Colors.white : AppColors.ink, fontWeight: selected ? FontWeight.w700 : FontWeight.w400),
                    selected: selected,
                    onSelected: (_) => _onCategorySelected(id),
                  );
                },
              ),
            ),
          const SizedBox(height: 4),
          Expanded(child: RefreshIndicator(onRefresh: _refresh, child: _buildProducts())),
        ],
      ),
    );
  }

  Widget _buildProducts() {
    if (_products.isEmpty) {
      if (_loading) return const Center(child: CircularProgressIndicator());
      if (_error != null) return StateMessage.error(message: _error!, onRetry: () => _loadPage(reset: true));
      final filtering = _searchController.text.trim().isNotEmpty || _selectedCategoryId != null;
      return StateMessage(
        icon: Icons.search_off,
        title: filtering ? 'ما لقينا شي مطابق' : 'ما في أصناف بهالفرع لسه',
        message: filtering ? 'جرّب كلمة أقصر أو شيل التصنيف.' : null,
        actionLabel: filtering ? 'اعرض كل الأصناف' : null,
        onAction: () {
          _searchController.clear();
          _onCategorySelected(null);
        },
      );
    }

    // ارتفاع الكرت = صورة + النص بحسب حجم خط الجهاز، فالخط الكبير ما بيقصّ الزر.
    final textScale = MediaQuery.textScalerOf(context).scale(14) / 14;
    return CustomScrollView(
      controller: _scrollController,
      physics: const AlwaysScrollableScrollPhysics(),
      slivers: [
        SliverPadding(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 16),
          sliver: SliverGrid.builder(
            gridDelegate: SliverGridDelegateWithMaxCrossAxisExtent(
                maxCrossAxisExtent: 230, mainAxisSpacing: 12, crossAxisSpacing: 12, mainAxisExtent: 200 + 72 * textScale),
            itemCount: _products.length,
            itemBuilder: (context, index) => ProductCard(key: ValueKey(_products[index].id), product: _products[index]),
          ),
        ),
        SliverToBoxAdapter(
          child: Padding(
            padding: const EdgeInsets.only(bottom: 24),
            child: _error != null
                ? Column(children: [
                    Text(_error!, textAlign: TextAlign.center, style: const TextStyle(color: AppColors.red)),
                    TextButton(onPressed: _loadPage, child: const Text('جرّب مرة تانية')),
                  ])
                : _loading
                    ? const Center(child: CircularProgressIndicator())
                    : const SizedBox.shrink(),
          ),
        ),
      ],
    );
  }
}
