import { Component, OnInit } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { CommonModule } from '@angular/common';
import { catchError, forkJoin, of } from 'rxjs';

interface Product {
  id: number;
  sku: string;
  name: string;
  category: string;
  price: number;
}

interface InventorySummary {
  productId: number;
  quantityOnHand: number;
}

@Component({
  selector: 'app-product-list',
  standalone: true,
  imports: [CommonModule],
  template: `
    <h2>Products</h2>
    <table *ngIf="products.length">
      <thead><tr><th>SKU</th><th>Name</th><th>Category</th><th>Price</th><th>Stock</th></tr></thead>
      <tbody>
        <tr *ngFor="let p of products">
          <td>{{p.sku}}</td><td>{{p.name}}</td><td>{{p.category}}</td><td>{{p.price | currency}}</td><td>{{stockByProductId.get(p.id) ?? 'N/A'}}</td>
        </tr>
      </tbody>
    </table>
  `
})
export class ProductListComponent implements OnInit {
  products: Product[] = [];
  stockByProductId = new Map<number, number>();

  constructor(private http: HttpClient) {}

  ngOnInit() {
    forkJoin({
      products: this.http.get<Product[]>('/api/products'),
      inventory: this.http.get<InventorySummary[]>('/api/inventory').pipe(catchError(() => of([])))
    }).subscribe(({ products, inventory }) => {
      this.stockByProductId = new Map(inventory.map(i => [i.productId, i.quantityOnHand]));
      this.products = products;
    });
  }
}
